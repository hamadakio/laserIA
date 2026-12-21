using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Gemini;

public interface IGeminiClient
{
    Task<List<GeminiModelInfo>> ListModelsAsync(string apiKey, int timeoutSeconds = 30, CancellationToken ct = default);
    Task<string> TestConnectionAsync(string apiKey, string modelId, int timeoutSeconds = 30, CancellationToken ct = default);
    Task<List<GeminiModelInfo>> ListModelsForSettingsAsync(GeminiSettings settings, string? overrideApiKey = null, CancellationToken ct = default) =>
        ListModelsAsync(string.IsNullOrWhiteSpace(overrideApiKey) ? settings.GetApiKey() : overrideApiKey.Trim(), settings.TimeoutSeconds, ct);
    Task<string> TestConnectionForSettingsAsync(GeminiSettings settings, string? overrideApiKey = null, string? overrideModelId = null, CancellationToken ct = default) =>
        TestConnectionAsync(
            string.IsNullOrWhiteSpace(overrideApiKey) ? settings.GetApiKey() : overrideApiKey.Trim(),
            string.IsNullOrWhiteSpace(overrideModelId) ? settings.GetActiveModelId() : overrideModelId.Trim(),
            settings.TimeoutSeconds, ct);
    IAsyncEnumerable<GeminiStreamEvent> StreamChatAsync(
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        CancellationToken ct = default);
}

public sealed class GeminiClient : IGeminiClient
{
    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = null
    };

    private readonly HttpMessageHandler? _customHandler;

    public GeminiClient(HttpMessageHandler? customHandler = null)
    {
        _customHandler = customHandler;
    }

    private HttpClient CreateHttp(int timeoutSeconds)
    {
        var client = _customHandler != null ? new HttpClient(_customHandler, false) : new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 300));
        return client;
    }

    public async Task<List<GeminiModelInfo>> ListModelsAsync(string apiKey, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new GeminiApiException("Chave de API do Gemini não configurada.");

        using var http = CreateHttp(timeoutSeconds);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models");
        req.Headers.Add("x-goog-api-key", apiKey.Trim());

        using var resp = await http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new GeminiApiException(ExtractGoogleError(body, (int)resp.StatusCode), (int)resp.StatusCode);

        var result = new List<GeminiModelInfo>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in modelsArr.EnumerateArray())
            {
                bool supportsGenerate = false;
                if (m.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var method in methods.EnumerateArray())
                    {
                        if (string.Equals(method.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsGenerate = true;
                            break;
                        }
                    }
                }
                if (!supportsGenerate) continue;

                var fullName = m.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                var id = fullName.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? fullName["models/".Length..] : fullName;
                if (!id.Contains("gemini", StringComparison.OrdinalIgnoreCase)) continue;

                var display = m.TryGetProperty("displayName", out var dEl) ? dEl.GetString() ?? id : id;
                var desc = m.TryGetProperty("description", out var descEl) ? descEl.GetString() ?? "" : "";
                result.Add(new GeminiModelInfo(id, display, desc));
            }
        }

        if (result.Count == 0)
            return GetFallbackModels();

        return result
            .OrderByDescending(m => ScoreModelPriority(m.Id))
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int ScoreModelPriority(string id)
    {
        int score = 0;
        var m = Regex.Match(id, @"gemini-(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int major = int.TryParse(m.Groups[1].Value, out var mj) ? mj : 0;
            int minor = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var mn) ? mn : 0;
            score += major * 1000 + minor * 100;
        }

        if (id.Contains("flash-lite", StringComparison.OrdinalIgnoreCase)) score += 60;
        else if (id.Contains("flash", StringComparison.OrdinalIgnoreCase)) score += 50;
        else if (id.Contains("pro", StringComparison.OrdinalIgnoreCase)) score += 40;

        if (id.Contains("-tts", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("image", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("robotics", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("computer-use", StringComparison.OrdinalIgnoreCase))
            score -= 5000;

        if (id.Contains("exp", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("preview", StringComparison.OrdinalIgnoreCase))
            score -= 20;

        return score;
    }

    public async Task<string> TestConnectionAsync(string apiKey, string modelId, int timeoutSeconds = 30, CancellationToken ct = default)
    {
        var settings = new GeminiSettings { ModelId = string.IsNullOrWhiteSpace(modelId) ? "gemini-3.5-flash-lite" : modelId };
        settings.SetApiKey(apiKey);

        var sb = new StringBuilder();
        await foreach (var ev in StreamChatAsync(
            settings,
            "Responda exatamente com 'OK' em uma palavra.",
            new[] { GeminiChatMessage.User("Teste de conexão.") },
            Array.Empty<GeminiToolDefinition>(),
            ct))
        {
            if (ev.Kind == GeminiStreamEventKind.TextDelta && ev.TextDelta != null)
                sb.Append(ev.TextDelta);
        }

        return sb.Length > 0 ? sb.ToString().Trim() : "OK";
    }

    public async IAsyncEnumerable<GeminiStreamEvent> StreamChatAsync(
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var apiKey = settings.GetApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new GeminiApiException("Chave de API do Gemini não configurada. Clique em '⚙ API' para inserir sua chave.");

        var model = string.IsNullOrWhiteSpace(settings.ModelId) ? "gemini-3.5-flash-lite" : settings.ModelId.Trim();
        var url = $"{BaseUrl}/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse";

        var payloadObj = BuildRequestPayload(settings, systemInstruction, history, tools, includeThinkingConfig: true);
        var json = JsonSerializer.Serialize(payloadObj, JsonOpts);

        using var http = CreateHttp(settings.TimeoutSeconds);
        HttpResponseMessage? resp = null;
        try
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Add("x-goog-api-key", apiKey);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }

            if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                if (errBody.Contains("thinking", StringComparison.OrdinalIgnoreCase))
                {
                    resp.Dispose();
                    resp = null;

                    var fallbackObj = BuildRequestPayload(settings, systemInstruction, history, tools, includeThinkingConfig: false);
                    var fallbackJson = JsonSerializer.Serialize(fallbackObj, JsonOpts);
                    using var retryReq = new HttpRequestMessage(HttpMethod.Post, url);
                    retryReq.Headers.Add("x-goog-api-key", apiKey);
                    retryReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    retryReq.Content = new StringContent(fallbackJson, Encoding.UTF8, "application/json");
                    resp = await http.SendAsync(retryReq, HttpCompletionOption.ResponseHeadersRead, ct);
                }
                else
                {
                    throw new GeminiApiException(ExtractGoogleError(errBody, (int)resp.StatusCode), (int)resp.StatusCode);
                }
            }

            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                throw new GeminiApiException(ExtractGoogleError(errBody, (int)resp.StatusCode), (int)resp.StatusCode);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var dataBuf = new StringBuilder();
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null)
                {
                    if (dataBuf.Length > 0)
                    {
                        foreach (var ev in ParseSseChunk(dataBuf.ToString()))
                            yield return ev;
                        dataBuf.Clear();
                    }
                    break;
                }

                if (line.Length == 0)
                {
                    if (dataBuf.Length > 0)
                    {
                        foreach (var ev in ParseSseChunk(dataBuf.ToString()))
                            yield return ev;
                        dataBuf.Clear();
                    }
                    continue;
                }

                if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    dataBuf.AppendLine(line[5..].TrimStart());
                }
            }
        }
        finally
        {
            resp?.Dispose();
        }

        yield return new GeminiStreamEvent(GeminiStreamEventKind.Completed);
    }

    private static List<GeminiStreamEvent> ParseSseChunk(string rawJson)
    {
        var events = new List<GeminiStreamEvent>();
        var trimmed = rawJson.Trim();
        if (trimmed.Length == 0 || trimmed == "[DONE]")
            return events;

        using var doc = JsonDocument.Parse(trimmed);
        var root = doc.RootElement;

        if (root.TryGetProperty("usageMetadata", out var umEl) && umEl.ValueKind == JsonValueKind.Object)
        {
            int prompt = umEl.TryGetProperty("promptTokenCount", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
            int output = umEl.TryGetProperty("candidatesTokenCount", out var cEl) && cEl.TryGetInt32(out var cv) ? cv : 0;
            int thoughts = umEl.TryGetProperty("thoughtsTokenCount", out var tEl) && tEl.TryGetInt32(out var tv) ? tv : 0;
            int total = umEl.TryGetProperty("totalTokenCount", out var totEl) && totEl.TryGetInt32(out var totv) ? totv : (prompt + output + thoughts);
            if (prompt > 0 || output > 0 || thoughts > 0 || total > 0)
            {
                events.Add(new GeminiStreamEvent(
                    GeminiStreamEventKind.Usage,
                    Usage: new GeminiUsageMetadata(prompt, output, thoughts, total)));
            }
        }

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
            return events;

        var first = candidates[0];
        if (!first.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
            return events;

        foreach (var part in parts.EnumerateArray())
        {
            bool isThought = part.TryGetProperty("thought", out var thEl) && thEl.ValueKind == JsonValueKind.True;
            string? thoughtSig = part.TryGetProperty("thoughtSignature", out var tsEl) && tsEl.ValueKind == JsonValueKind.String
                ? tsEl.GetString()
                : null;

            if (!isThought && part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
            {
                var txt = textEl.GetString();
                if (!string.IsNullOrEmpty(txt))
                    events.Add(new GeminiStreamEvent(GeminiStreamEventKind.TextDelta, TextDelta: txt));
            }

            if (part.TryGetProperty("functionCall", out var fcEl) && fcEl.ValueKind == JsonValueKind.Object)
            {
                var name = fcEl.TryGetProperty("name", out var fnEl) ? fnEl.GetString() ?? "" : "";
                var args = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                if (fcEl.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in argsEl.EnumerateObject())
                        args[prop.Name] = prop.Value.Clone();
                }

                events.Add(new GeminiStreamEvent(GeminiStreamEventKind.ToolCall, ToolCall: new GeminiToolCall
                {
                    Name = name,
                    Arguments = args,
                    ThoughtSignature = thoughtSig
                }));
            }
        }

        return events;
    }

    private static Dictionary<string, object> BuildRequestPayload(
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        bool includeThinkingConfig = true)
    {
        var contents = new List<object>();

        foreach (var msg in history)
        {
            var parts = new List<object>();

            if (msg.Role == "function" && !string.IsNullOrEmpty(msg.ToolResponseName))
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["functionResponse"] = new Dictionary<string, object>
                    {
                        ["name"] = msg.ToolResponseName,
                        ["response"] = new Dictionary<string, object>
                        {
                            ["result"] = msg.ToolResponseJson ?? JsonDocument.Parse("{}").RootElement
                        }
                    }
                });

                contents.Add(new Dictionary<string, object>
                {
                    ["role"] = "user",
                    ["parts"] = parts
                });
                continue;
            }

            if (!string.IsNullOrEmpty(msg.Text))
                parts.Add(new Dictionary<string, object> { ["text"] = msg.Text });

            foreach (var media in msg.Attachments)
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["inlineData"] = new Dictionary<string, object>
                    {
                        ["mimeType"] = media.MimeType,
                        ["data"] = media.Base64Data
                    }
                });
            }

            foreach (var tc in msg.ToolCalls)
            {
                var p = new Dictionary<string, object>
                {
                    ["functionCall"] = new Dictionary<string, object>
                    {
                        ["name"] = tc.Name,
                        ["args"] = tc.Arguments
                    }
                };
                if (!string.IsNullOrEmpty(tc.ThoughtSignature))
                    p["thoughtSignature"] = tc.ThoughtSignature;
                parts.Add(p);
            }

            if (parts.Count == 0) continue;

            contents.Add(new Dictionary<string, object>
            {
                ["role"] = msg.Role == "model" ? "model" : "user",
                ["parts"] = parts
            });
        }

        var genConfig = new Dictionary<string, object>
        {
            ["temperature"] = settings.Temperature
        };

        if (includeThinkingConfig)
        {
            var modelLower = (settings.ModelId ?? string.Empty).ToLowerInvariant();
            if (modelLower.Contains("2.5"))
            {
                int budget = settings.ThinkingLevel switch
                {
                    AiThinkingLevel.Off => 0,
                    AiThinkingLevel.Low => 1024,
                    AiThinkingLevel.Medium => 4096,
                    AiThinkingLevel.High => 12288,
                    _ => 1024
                };
                genConfig["thinkingConfig"] = new Dictionary<string, object>
                {
                    ["thinkingBudget"] = budget
                };
            }
            else
            {
                string levelStr = settings.ThinkingLevel switch
                {
                    AiThinkingLevel.Off => "MINIMAL",
                    AiThinkingLevel.Low => "LOW",
                    AiThinkingLevel.Medium => "MEDIUM",
                    AiThinkingLevel.High => "HIGH",
                    _ => "LOW"
                };
                genConfig["thinkingConfig"] = new Dictionary<string, object>
                {
                    ["thinkingLevel"] = levelStr
                };
            }
        }

        var root = new Dictionary<string, object>
        {
            ["contents"] = contents,
            ["generationConfig"] = genConfig
        };

        if (!string.IsNullOrWhiteSpace(systemInstruction))
        {
            root["systemInstruction"] = new Dictionary<string, object>
            {
                ["parts"] = new[] { new Dictionary<string, object> { ["text"] = systemInstruction } }
            };
        }

        if (tools.Count > 0)
        {
            root["tools"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["functionDeclarations"] = tools.Select(t => new Dictionary<string, object>
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = t.ParametersSchema
                    }).ToArray()
                }
            };
        }

        return root;
    }

    private static string ExtractGoogleError(string body, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return $"Gemini API ({statusCode}): {msg.GetString()}";
            }
        }
        catch { }
        return $"Gemini API retornou erro HTTP {statusCode}: {body}";
    }

    public static List<GeminiModelInfo> GetFallbackModels() => new()
    {
        new("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite (Recomendado)", "Mais recente, rápido, multimodal e econômico"),
        new("gemini-3.5-flash", "Gemini 3.5 Flash", "Alta velocidade e precisão multimodal"),
        new("gemini-3.5-pro", "Gemini 3.5 Pro", "Raciocínio avançado e visão complexa"),
        new("gemini-3-flash", "Gemini 3 Flash", "Equilíbrio velocidade/qualidade"),
        new("gemini-2.5-flash-lite", "Gemini 2.5 Flash-Lite (Econômico)", "Menor e ultra rápido para tarefas diretas"),
        new("gemini-2.0-flash-lite", "Gemini 2.0 Flash-Lite (Leve)", "Modelo compacto legado"),
        new("gemini-2.5-pro", "Gemini 2.5 Pro", "Modelo legado Pro")
    };
}
