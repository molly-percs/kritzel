using System.Text.Json.Nodes;

namespace Kritzel.Core.Processing;

/// <summary>
/// Chat Completions body for OpenAI, Gemini's OpenAI-compatible endpoint, and
/// compatible servers. <c>reasoning_effort</c> is sent only when the model
/// accepts it, because models that do not answer it with a 400.
/// </summary>
public static class OpenAiRequest
{
    public static JsonObject Body(string model, string system, string prompt, string? effort = null, bool supportsEffort = false)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = prompt }),
        };
        if (supportsEffort && !string.IsNullOrWhiteSpace(effort) && effort != ModelChoices.NoEffort)
            body["reasoning_effort"] = effort;
        return body;
    }
}
