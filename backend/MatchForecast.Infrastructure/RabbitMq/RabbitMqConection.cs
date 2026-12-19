using System.Text;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace MatchForecast.Infrastructure.RabbitMq;

/*
 * RabbitMQ bağlantısı (uygulama boyunca tek bağlantı, singleton). Kopan bağlantı ilk kullanımda yeniden açılır; ayrıca istemcinin otomatik kurtarması açıktır.
 * - Kuyruklar (ana kuyruk ve DLQ) her kanal açılışında kalıcı (durable) olarak tanımlanır; varsa dokunulmaz.
 * - Yayın: tek paylaşılan, yayın onaylı (publisher confirm) kanal üzerinden, kilitle sırayla; BasicPublishAsync broker onayı gelene kadar bekler, onay gelmezse ya da kuyruğa yönlenemezse exception fırlatır.
 * - Mesaj başlıkları Kafka ile aynı adları kullanır (KafkaClientFactory sabitleri): tüketici, DLQ ve panel iki kuyrukta da aynı bilgiyi okur.
 */
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> logger) : IAsyncDisposable
{
    // Mesajın maç numarası (Kafka'daki key karşılığı) ve DLQ kaydının kimliği (panelde Kafka'daki offset yerine kullanılır).
    public const string FixtureIdHeader = "fixture-id";
    public const string DlqIdHeader = "dlq-id";

    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _publishChannel;
    private static long _lastDlqId;

    private RabbitMqOptions Opt => options.Value;

    /// <summary>
    /// Açık bağlantıyı döner; yoksa ya da kopmuşsa yenisini açar.
    /// </summary>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Açık bağlantı</returns>
    public async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true } open)
            return open;

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true } again)
                return again;

            if (_connection is not null)
                await _connection.DisposeAsync();

            var factory = new ConnectionFactory
            {
                HostName = Opt.HostName,
                Port = Opt.Port,
                UserName = Opt.UserName,
                Password = Opt.Password,
                VirtualHost = Opt.VirtualHost,
                ClientProvidedName = "matchforecast-api",
                AutomaticRecoveryEnabled = true,
                RequestedConnectionTimeout = TimeSpan.FromMilliseconds(Math.Max(1000, Opt.PublishTimeoutMs))
            };
            _connection = await factory.CreateConnectionAsync(cancellationToken);
            if (logger.IsEnabled(LogLevel.Information))
                logger.LogInformation("RabbitMQ connection opened to {Host}:{Port}.", Opt.HostName, Opt.Port);

            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    /// <summary>
    /// Yeni kanal açar ve kuyrukları tanımlar (tüketici ve DLQ okuması için; çağıran kapatır).
    /// </summary>
    /// <param name="confirmations">Yayın onayı açık olsun mu (bu kanaldan yayın yapılacaksa)</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Açık kanal</returns>
    public async Task<IChannel> CreateChannelAsync(bool confirmations, CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync(cancellationToken);
        var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: confirmations, publisherConfirmationTrackingEnabled: confirmations),
            cancellationToken);
        await channel.QueueDeclareAsync(Opt.Queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(Opt.DlqQueue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: cancellationToken);

        return channel;
    }

    /// <summary>
    /// Kuyruğa kalıcı mesaj yazar ve broker onayını bekler (PublishTimeoutMs ile sınırlı).
    /// </summary>
    /// <param name="queue">Hedef kuyruk</param>
    /// <param name="body">Mesaj gövdesi (JSON)</param>
    /// <param name="headers">Mesaj başlıkları</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Mesaj broker'da kalıcı olunca tamamlanan görev</returns>
    public async Task PublishAsync(string queue, string body, IDictionary<string, object?> headers, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Math.Max(500, Opt.PublishTimeoutMs));
        await _publishLock.WaitAsync(timeout.Token);
        try
        {
            if (_publishChannel is not { IsOpen: true })
            {
                if (_publishChannel is not null)
                    await _publishChannel.DisposeAsync();

                _publishChannel = await CreateChannelAsync(true, timeout.Token);
            }

            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "application/json",
                MessageId = Guid.NewGuid().ToString(),
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                Headers = headers
            };
            await _publishChannel.BasicPublishAsync(string.Empty, queue, true, properties, Encoding.UTF8.GetBytes(body), timeout.Token);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    /// <summary>
    /// Mesaj başlıkları: olay türü, şema sürümü, maç numarası ve varsa işlem bilgisi (Kafka başlıklarıyla aynı adlar).
    /// </summary>
    /// <param name="fixtureId">Maç numarası</param>
    /// <param name="eventType">Olay türü (ForecastGenerated / ForecastViewed)</param>
    /// <param name="request">İşlem bilgisi (yoksa yazılmaz)</param>
    /// <returns>Başlık sözlüğü</returns>
    public static Dictionary<string, object?> Headers(int fixtureId, string eventType, ForecastRequestInfo? request)
    {
        var headers = new Dictionary<string, object?>
        {
            [KafkaClientFactory.EventTypeHeader] = eventType,
            [KafkaClientFactory.SchemaVersionHeader] = KafkaClientFactory.ForecastGeneratedSchemaVersion,
            [FixtureIdHeader] = fixtureId
        };
        if (request is not null)
        {
            headers[KafkaClientFactory.RequestIdHeader] = request.UniqueId.ToString();
            headers[KafkaClientFactory.InitiatedByHeader] = request.InitiatedBy;
            headers[KafkaClientFactory.RequestedAtHeader] = request.RequestedAt.ToString("O");
            headers[KafkaClientFactory.RequestKindHeader] = request.Kind.ToString();
        }

        return headers;
    }

    /// <summary>
    /// Başlığı metin olarak okur: RabbitMQ metin başlıklarını bayt dizisi olarak teslim eder; sayılar olduğu gibi gelir.
    /// </summary>
    /// <param name="headers">Mesaj başlıkları (null olabilir)</param>
    /// <param name="name">Başlık adı</param>
    /// <returns>Başlık değeri ya da null</returns>
    public static string? ReadHeader(IDictionary<string, object?>? headers, string name) =>
        headers is not null && headers.TryGetValue(name, out var value)
            ? value switch
            {
                null => null,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string text => text,
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
            }
            : null;

    /// <summary>
    /// Başlığı sayı olarak okur (maç numarası, DLQ kimliği); yoksa ya da sayı değilse null.
    /// </summary>
    /// <param name="headers">Mesaj başlıkları (null olabilir)</param>
    /// <param name="name">Başlık adı</param>
    /// <returns>Sayı ya da null</returns>
    public static long? ReadLong(IDictionary<string, object?>? headers, string name) =>
        long.TryParse(ReadHeader(headers, name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>
    /// Yeni DLQ kaydı kimliği: artan ve uygulama yeniden başlasa da öncekilerden büyük (milisaniye zamanı × 1000 ile başlar).
    /// </summary>
    /// <returns>Benzersiz kimlik</returns>
    public static long NextDlqId()
    {
        var seed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        while (true)
        {
            var last = Interlocked.Read(ref _lastDlqId);
            var next = Math.Max(last + 1, seed);
            if (Interlocked.CompareExchange(ref _lastDlqId, next, last) == last)
                return next;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_publishChannel is not null)
            await _publishChannel.DisposeAsync();

        if (_connection is not null)
            await _connection.DisposeAsync();

        _connectionLock.Dispose();
        _publishLock.Dispose();
    }
}