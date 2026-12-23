using System.Text.Json.Nodes;

namespace Kritzel.Core.Processing;

public static class AnthropicRequest
{
    /// <summary>
    /// The Messages API body for one question. Effort goes inside
    /// <c>output_config</c>, always: Opus 5.5 quietly falls back to medium when it
    /// is missing. No <c>thinking</c> block and no sampling parameters, because
    /// the current models answer <c>thinking.disabled</c> or a <c>budget_tokens</c>
    /// with a 400.
    /// </summary>
    public static JsonObject Body(string model, string effort, string system, string prompt) => new()
    {
        ["model"] = model,
        ["max_tokens"] = 8_000,
        ["system"] = system,
        ["output_config"] = new JsonObject { ["effort"] = effort },
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
    };
}
