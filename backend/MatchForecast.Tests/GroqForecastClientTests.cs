using System.Net;
using System.Text;
using System.Text.Json;
using MatchForecast.Infrastructure.AI.Groq;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Models.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatchForecast.Tests;

public class GroqForecastClientTests
{
    private static GroqForecastClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responder, Action<HttpRequestMessage, string>? capture = null,
        string apiKey = "gsk_test_key_123456", string model = "test-model", int groqMaxTokens = 0)
    {
        var http = new HttpClient(new StubHandler(responder, capture)) { BaseAddress = new Uri("https://api.groq.com/openai/v1/") };
        var options = Options.Create(new AiOptions
        {
            MaxTokens = 1234,
            Groq = new AiProviderOptions { ApiKey = apiKey, Model = model, ThinkingLevel = "low", MaxTokens = groqMaxTokens }
        });

        return new GroqForecastClient(http, options, NullLogger<GroqForecastClient>.Instance);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task CompleteAsync_ReturnsContentAndUsage_AndSendsExpectedRequest()
    {
        string? path = null, sentBody = null;
        var client = CreateClient(
            _ => Json(HttpStatusCode.OK, """{"choices":[{"index":0,"message":{"role":"assistant","content":"{\"summary\":\"ok\"}"},"finish_reason":"stop"}],"usage":{"prompt_tokens":812,"completion_tokens":640}}"""),
            (req, body) => { path = req.RequestUri!.AbsolutePath; sentBody = body; });

        var completion = await client.CompleteAsync("sys", "user", CancellationToken.None);

        Assert.Equal("""{"summary":"ok"}""", completion.Text);
        Assert.Equal(812, completion.InputTokens);
        Assert.Equal(640, completion.OutputTokens);
        Assert.Equal("/openai/v1/chat/completions", path);
        using var doc = JsonDocument.Parse(sentBody!);
        var root = doc.RootElement;
        Assert.Equal("test-model", root.GetProperty("model").GetString());
        Assert.Equal(1234, root.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("user", root.GetProperty("messages")[1].GetProperty("content").GetString());
        Assert.False(root.TryGetProperty("reasoning_effort", out _)); // gpt-oss olmayan model: gönderilmez
    }

    // gpt-oss: düşünme seviyesi gönderilir; Ai:Groq:MaxTokens, Ai:MaxTokens'ın yerine geçer.
    [Fact]
    public async Task CompleteAsync_SendsReasoningEffortAndGroqMaxTokens_ForGptOss()
    {
        string? sentBody = null;
        var client = CreateClient(
            _ => Json(HttpStatusCode.OK, """{"choices":[{"message":{"content":"{}"},"finish_reason":"stop"}]}"""),
            (_, body) => sentBody = body, model: "openai/gpt-oss-120b", groqMaxTokens: 4000);

        await client.CompleteAsync("s", "u", CancellationToken.None);

        using var doc = JsonDocument.Parse(sentBody!);
        Assert.Equal("low", doc.RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(4000, doc.RootElement.GetProperty("max_completion_tokens").GetInt32());
    }

    [Theory]
    [InlineData("openai/gpt-oss-120b", "minimal", "low")]
    [InlineData("openai/gpt-oss-120b", "high", "high")]
    [InlineData("openai/gpt-oss-120b", "", null)]
    [InlineData("llama-3.3-70b-versatile", "low", null)]
    public void ReasoningEffort_OnlyForGptOss(string model, string level, string? expected) =>
        Assert.Equal(expected, GroqForecastClient.ReasoningEffort(model, level));

    [Fact]
    public async Task CompleteAsync_ThrowsTokenLimit_WhenFinishReasonIsLength()
    {
        var client = CreateClient(_ => Json(HttpStatusCode.OK, """{"choices":[{"message":{"content":"{\"summ"},"finish_reason":"length"}]}"""));

        var ex = await Assert.ThrowsAsync<ForecastException>(() => client.CompleteAsync("s", "u", CancellationToken.None));
        Assert.Contains("Ai:MaxTokens", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 503)]
    [InlineData(HttpStatusCode.Unauthorized, 502)]
    [InlineData(HttpStatusCode.BadRequest, 502)]
    public async Task CompleteAsync_DoesNotLeakRawProviderError(HttpStatusCode status, int expectedStatus)
    {
        var client = CreateClient(_ => Json(status, """{"error":{"message":"Rate limit reached for org_secret42"}}"""));

        var ex = await Assert.ThrowsAsync<ForecastException>(() => client.CompleteAsync("s", "u", CancellationToken.None));

        Assert.DoesNotContain("org_secret42", ex.Message);
        Assert.Equal(expectedStatus, ex.StatusCode);
        Assert.Equal((int)status, ex.UpstreamStatusCode);
    }

    [Fact]
    public async Task CompleteAsync_Throws_WhenApiKeyMissing()
    {
        var called = false;
        var client = CreateClient(_ => { called = true; return Json(HttpStatusCode.OK, "{}"); }, apiKey: "");

        var ex = await Assert.ThrowsAsync<ForecastException>(() => client.CompleteAsync("s", "u", CancellationToken.None));
        Assert.Contains("Ai:Groq:ApiKey", ex.Message);
        Assert.False(called);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder, Action<HttpRequestMessage, string>? capture) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (capture is not null)
                capture(request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));

            return responder(request);
        }
    }
}