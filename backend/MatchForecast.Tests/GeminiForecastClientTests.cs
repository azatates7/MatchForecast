using System.Net;
using System.Text;
using System.Text.Json;
using MatchForecast.Infrastructure.AI.Gemini;
using MatchForecast.Infrastructure.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

// Çağrıya özel düşünme seviyesi (Bana Sor) genel ayarın yerine geçer; boşsa genel ayar gider.
public class GeminiForecastClientTests
{
    [Theory]
    [InlineData("minimal", "minimal")]
    [InlineData(null, "low")]
    [InlineData("", "low")]
    public async Task CompleteAsync_SendsTheCallsThinkingLevel(string? level, string expected)
    {
        var handler = new StubHandler();
        var options = Microsoft.Extensions.Options.Options.Create(new AiOptions());
        options.Value.Gemini.ApiKey = "test";
        options.Value.Gemini.ThinkingLevel = "low";
        var client = new GeminiForecastClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, options,
            NullLogger<GeminiForecastClient>.Instance);

        var completion = await client.CompleteAsync("s", "u", level, CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Body);
        Assert.Equal(expected, body.RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());
        Assert.Equal(("ok", 7), (completion.Text, completion.OutputTokens));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"candidates":[{"content":{"parts":[{"text":"ok"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":3,"thoughtsTokenCount":4}}
                    """, Encoding.UTF8, "application/json")
            };
        }
    }
}
