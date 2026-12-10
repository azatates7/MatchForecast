using System.Net;
using MatchForecast.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

public class HttpResilienceTests
{
    [Fact]
    public async Task ExternalApi_RetriesGet_OnServiceUnavailable()
    {
        var stub = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var http = CreateClient(stub, b => b.AddExternalApiResilience(TimeSpan.FromSeconds(5), maxRetries: 1));

        var res = await http.GetAsync("https://api.test/fixtures");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(2, stub.Calls);
    }

    [Fact]
    public async Task ExternalApi_DoesNotRetryPost()
    {
        var stub = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var http = CreateClient(stub, b => b.AddExternalApiResilience(TimeSpan.FromSeconds(5), maxRetries: 1));

        var res = await http.PostAsync("https://api.test/fixtures", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task Ai_RetriesPostOnce_OnServiceUnavailable()
    {
        var stub = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var http = CreateClient(stub, b => b.AddAiResilience(TimeSpan.FromSeconds(10)));

        var res = await http.PostAsync("https://ai.test/generate", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(2, stub.Calls);
    }

    [Fact]
    public async Task Ai_DoesNotRetry_OnTooManyRequests()
    {
        var stub = new SequenceHandler(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var http = CreateClient(stub, b => b.AddAiResilience(TimeSpan.FromSeconds(10)));

        var res = await http.PostAsync("https://ai.test/generate", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public void Pipelines_PassOptionValidation_ForProductionValues()
    {
        // Üretimdeki süreler: Polly doğrulaması (örnekleme süresi >= 2 x deneme, toplam >= deneme) hat kurulurken çalışır.
        var services = new ServiceCollection();
        services.AddHttpClient("football").AddExternalApiResilience(TimeSpan.FromSeconds(30), maxRetries: 1);
        services.AddHttpClient("weather").AddExternalApiResilience(TimeSpan.FromSeconds(10));
        services.AddHttpClient("referee").AddExternalApiResilience(TimeSpan.FromSeconds(8), maxRetries: 1);
        services.AddHttpClient("ai").AddAiResilience(Infrastructure.DependencyInjection.AiBudget);
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        foreach (var name in new[] { "football", "weather", "referee", "ai" })
            Assert.NotNull(factory.CreateClient(name));
    }

    private static HttpClient CreateClient(SequenceHandler stub, Action<IHttpClientBuilder> configure)
    {
        var services = new ServiceCollection();
        var builder = services.AddHttpClient("test").ConfigurePrimaryHttpMessageHandler(() => stub);
        configure(builder);
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("test");
    }

    // Sırayla verilen durum kodlarını döner; liste bitince sonuncuyu tekrarlar.
    private sealed class SequenceHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            return Task.FromResult(new HttpResponseMessage(statuses[Math.Min(index, statuses.Length - 1)]));
        }
    }
}