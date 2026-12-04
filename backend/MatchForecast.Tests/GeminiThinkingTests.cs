using System.Text.Json;
using MatchForecast.Infrastructure.AI.Gemini;

namespace MatchForecast.Tests;

// generationConfig: düşünme seviyesi verilirse thinkingConfig.thinkingLevel eklenir; boşsa alan hiç gönderilmez.
public class GeminiThinkingTests
{
    private static string Json(string? level) =>
        JsonSerializer.Serialize(GeminiThinking.GenerationConfig(8000, level), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Fact]
    public void AddsThinkingLevel_WhenSet() =>
        Assert.Equal("""{"maxOutputTokens":8000,"thinkingConfig":{"thinkingLevel":"low"}}""", Json(" LOW "));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void OmitsThinkingConfig_WhenEmpty(string? level) =>
        Assert.Equal("""{"maxOutputTokens":8000}""", Json(level));
}