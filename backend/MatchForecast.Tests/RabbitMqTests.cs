using System.Text;
using MatchForecast.Api.Services.Kafka;
using MatchForecast.Api.Services.RabbitMq;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.RabbitMq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;

namespace MatchForecast.Tests;

// RabbitMQ'nun broker gerektirmeyen kısımları: başlık okuma, DLQ kimliği / başlıkları, panel satırı ve bozuk mesajın DLQ'ya yönlenmesi.
public class RabbitMqTests
{
    private static readonly Microsoft.Extensions.Options.IOptions<RabbitMqOptions> Options =
        Microsoft.Extensions.Options.Options.Create(new RabbitMqOptions { Enabled = true, MaxPersistAttempts = 1 });

    [Fact]
    public void ReadHeader_DecodesBytesStringsAndNumbers()
    {
        // RabbitMQ metin başlıklarını bayt dizisi olarak teslim eder; sayılar olduğu gibi gelir.
        var headers = new Dictionary<string, object?>
        {
            ["a"] = Encoding.UTF8.GetBytes("Göztepe"), ["b"] = "metin", ["c"] = 42, ["d"] = 7L, ["e"] = null
        };

        Assert.Equal("Göztepe", RabbitMqConnection.ReadHeader(headers, "a"));
        Assert.Equal("metin", RabbitMqConnection.ReadHeader(headers, "b"));
        Assert.Equal(42L, RabbitMqConnection.ReadLong(headers, "c"));
        Assert.Equal(7L, RabbitMqConnection.ReadLong(headers, "d"));
        Assert.Null(RabbitMqConnection.ReadHeader(headers, "e"));
        Assert.Null(RabbitMqConnection.ReadLong(headers, "b"));
        Assert.Null(RabbitMqConnection.ReadHeader(null, "a"));
    }

    [Fact]
    public void DlqHeaders_KeepOriginal_ReplaceErrorAndAssignIncreasingId()
    {
        var original = new Dictionary<string, object?>
        {
            [KafkaClientFactory.EventTypeHeader] = Encoding.UTF8.GetBytes(KafkaClientFactory.ForecastGeneratedEventType),
            [KafkaClientFactory.ErrorHeader] = "eski hata",
            [RabbitMqConnection.DlqIdHeader] = 1L
        };

        var first = RabbitMqPersistenceConsumer.DlqHeaders(original, "JsonException: bozuk");
        var second = RabbitMqPersistenceConsumer.DlqHeaders(original, "JsonException: bozuk");

        Assert.Equal(KafkaClientFactory.ForecastGeneratedEventType, RabbitMqConnection.ReadHeader(first, KafkaClientFactory.EventTypeHeader));
        Assert.Equal("JsonException: bozuk", RabbitMqConnection.ReadHeader(first, KafkaClientFactory.ErrorHeader));
        Assert.True(RabbitMqConnection.ReadLong(second, RabbitMqConnection.DlqIdHeader) > RabbitMqConnection.ReadLong(first, RabbitMqConnection.DlqIdHeader));
        Assert.True(RabbitMqConnection.ReadLong(first, RabbitMqConnection.DlqIdHeader) > 1);
    }

    [Fact]
    public void ToResponse_UsesDlqIdAsOffset_AndShowsErrorAndPreview()
    {
        var headers = new Dictionary<string, object?>
        {
            [RabbitMqConnection.DlqIdHeader] = 1234L,
            [RabbitMqConnection.FixtureIdHeader] = 0,
            [KafkaClientFactory.ErrorHeader] = Encoding.UTF8.GetBytes("JsonException: Forecast message has no match.")
        };

        var row = RabbitMqDlqService.ToResponse(KafkaDlqService.TestMessageBody, headers, new AmqpTimestamp(1_797_600_000));

        Assert.Equal((0, 1234L, 0), (row.Partition, row.Offset, row.FixtureId));
        Assert.Equal("JsonException: Forecast message has no match.", row.Error);
        Assert.Null(row.Match);
        Assert.Equal(KafkaDlqService.TestMessageBody, row.Preview);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_797_600_000), row.Timestamp);
    }

    [Fact]
    public async Task ProcessAsync_SendsTheTestMessageToDlq_WithReason()
    {
        // Panelin "test hatası" mesajı: geçerli JSON ama maç bilgisi yok; kayda gitmeden DLQ'ya yönlenir.
        var consumer = new RabbitMqPersistenceConsumer(
            new RabbitMqConnection(Options, NullLogger<RabbitMqConnection>.Instance),
            Mock.Of<IServiceScopeFactory>(), Options, NullLogger<RabbitMqPersistenceConsumer>.Instance);
        var headers = RabbitMqConnection.Headers(0, KafkaClientFactory.ForecastGeneratedEventType, null);

        var error = await consumer.ProcessAsync(KafkaDlqService.TestMessageBody, name => RabbitMqConnection.ReadHeader(headers, name), CancellationToken.None);

        Assert.Equal("JsonException: Forecast message has no match.", error);
    }
}