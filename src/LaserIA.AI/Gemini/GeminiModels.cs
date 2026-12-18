using System.Text.Json;

namespace LaserIA.AI.Gemini;

public sealed record GeminiModelInfo(string Id, string DisplayName, string Description);

public sealed record GeminiMediaAttachment(string MimeType, string Base64Data);

public sealed class GeminiToolCall
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, JsonElement> Arguments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ThoughtSignature { get; set; }
}

public sealed class GeminiChatMessage
{
    public string Role { get; set; } = "user"; // user | model | function
    public string? Text { get; set; }
    public List<GeminiMediaAttachment> Attachments { get; set; } = new();
    public List<GeminiToolCall> ToolCalls { get; set; } = new();
    public string? ToolResponseName { get; set; }
    public JsonElement? ToolResponseJson { get; set; }

    public static GeminiChatMessage User(string text, params GeminiMediaAttachment[] media) => new()
    {
        Role = "user",
        Text = text,
        Attachments = media.ToList()
    };

    public static GeminiChatMessage ModelText(string text) => new()
    {
        Role = "model",
        Text = text
    };

    public static GeminiChatMessage ModelToolCalls(string? text, List<GeminiToolCall> calls) => new()
    {
        Role = "model",
        Text = text,
        ToolCalls = calls
    };

    public static GeminiChatMessage ToolResult(string toolName, string resultJson)
    {
        using var doc = JsonDocument.Parse(resultJson);
        return new GeminiChatMessage
        {
            Role = "function",
            ToolResponseName = toolName,
            ToolResponseJson = doc.RootElement.Clone()
        };
    }
}

public sealed class GeminiToolDefinition
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public object ParametersSchema { get; init; } = new { type = "object", properties = new { } };
}

public sealed record GeminiUsageMetadata(int PromptTokens, int OutputTokens, int ThoughtsTokens, int TotalTokens);

public enum GeminiStreamEventKind
{
    TextDelta = 0,
    ToolCall = 1,
    Completed = 2,
    Usage = 3
}

public sealed record GeminiStreamEvent(
    GeminiStreamEventKind Kind,
    string? TextDelta = null,
    GeminiToolCall? ToolCall = null,
    GeminiUsageMetadata? Usage = null);

public sealed class GeminiApiException : Exception
{
    public int? StatusCode { get; }

    public GeminiApiException(string message, int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }
}
