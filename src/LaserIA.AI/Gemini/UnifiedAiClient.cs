using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Gemini;

public sealed class UnifiedAiClient : IGeminiClient
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Regex TextToolCallBlockRegex = new(
        @"```(?:tool_call|json)\s*(\{[\s\S]*?\})\s*```",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly GeminiClient _gemini;
    private readonly HttpMessageHandler? _customHandler;

    public UnifiedAiClient(HttpMessageHandler? customHandler = null)
    {
        _customHandler = customHandler;
        _gemini = new GeminiClient(customHandler);
    }

    private HttpClient CreateHttp(int timeoutSeconds)
    {
        var client = _customHandler != null ? new HttpClient(_customHandler, false) : new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 300));
        return client;
    }

    public Task<List<GeminiModelInfo>> ListModelsAsync(string apiKey, int timeoutSeconds = 30, CancellationToken ct = default) =>
        _gemini.ListModelsAsync(apiKey, timeoutSeconds, ct);

    public Task<string> TestConnectionAsync(string apiKey, string modelId, int timeoutSeconds = 30, CancellationToken ct = default) =>
        _gemini.TestConnectionAsync(apiKey, modelId, timeoutSeconds, ct);

    public async Task<List<GeminiModelInfo>> ListModelsForSettingsAsync(
        GeminiSettings settings,
        string? overrideApiKey = null,
        CancellationToken ct = default)
    {
        return settings.Provider switch
        {
            AiProviderKind.Ollama => await ListOllamaModelsAsync(settings.LocalEndpointUrl, settings.TimeoutSeconds, ct),
            AiProviderKind.OpenAiCompatible => await ListOpenAiModelsAsync(
                settings.LocalEndpointUrl,
                string.IsNullOrWhiteSpace(overrideApiKey) ? settings.GetLocalApiKey() : overrideApiKey.Trim(),
                settings.TimeoutSeconds,
                ct),
            _ => await _gemini.ListModelsAsync(
                string.IsNullOrWhiteSpace(overrideApiKey) ? settings.GetApiKey() : overrideApiKey.Trim(),
                settings.TimeoutSeconds,
                ct)
        };
    }

    public async Task<string> TestConnectionForSettingsAsync(
        GeminiSettings settings,
        string? overrideApiKey = null,
        string? overrideModelId = null,
        CancellationToken ct = default)
    {
        var testSettings = settings.CloneWithOverride(
            string.IsNullOrWhiteSpace(overrideModelId) ? settings.GetActiveModelId() : overrideModelId.Trim(),
            AiThinkingLevel.Off);
        if (!string.IsNullOrWhiteSpace(overrideApiKey))
        {
            if (testSettings.Provider == AiProviderKind.Gemini) testSettings.SetApiKey(overrideApiKey.Trim());
            else testSettings.SetLocalApiKey(overrideApiKey.Trim());
        }

        var sb = new StringBuilder();
        await foreach (var ev in StreamChatAsync(
            testSettings,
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

    public IAsyncEnumerable<GeminiStreamEvent> StreamChatAsync(
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        CancellationToken ct = default)
    {
        return settings.Provider switch
        {
            AiProviderKind.Ollama => StreamOllamaAsync(settings, systemInstruction, history, tools, ct),
            AiProviderKind.OpenAiCompatible => StreamOpenAiCompatibleAsync(settings, systemInstruction, history, tools, ct),
            _ => _gemini.StreamChatAsync(settings, systemInstruction, history, tools, ct)
        };
    }

    // ==================== OLLAMA ====================
    private async Task<List<GeminiModelInfo>> ListOllamaModelsAsync(string endpointUrl, int timeoutSeconds, CancellationToken ct)
    {
        var baseUrl = string.IsNullOrWhiteSpace(endpointUrl) ? "http://127.0.0.1:11434" : endpointUrl.Trim().TrimEnd('/');
        try
        {
            using var http = CreateHttp(Math.Min(timeoutSeconds, 20));
            using var resp = await http.GetAsync($"{baseUrl}/api/tags", ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new GeminiApiException($"Ollama ({(int)resp.StatusCode}): {body}", (int)resp.StatusCode);

            var list = new List<GeminiModelInfo>();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in arr.EnumerateArray())
                {
                    var name = m.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string paramSize = "";
                    string quant = "";
                    if (m.TryGetProperty("details", out var det) && det.ValueKind == JsonValueKind.Object)
                    {
                        if (det.TryGetProperty("parameter_size", out var pEl)) paramSize = pEl.GetString() ?? "";
                        if (det.TryGetProperty("quantization_level", out var qEl)) quant = qEl.GetString() ?? "";
                    }
                    var display = string.IsNullOrWhiteSpace(paramSize) ? name : $"{name} ({paramSize})";
                    var desc = string.IsNullOrWhiteSpace(quant) ? "Modelo local Ollama" : $"Ollama • {quant}";
                    list.Add(new GeminiModelInfo(name, display, desc));
                }
            }
            return list;
        }
        catch (GeminiApiException) { throw; }
        catch (Exception ex)
        {
            throw new GeminiApiException(
                $"Não foi possível conectar ao Ollama em {baseUrl}. Certifique-se de que o Ollama está rodando ('ollama serve'). Detalhe: {ex.Message}",
                inner: ex);
        }
    }

    private async IAsyncEnumerable<GeminiStreamEvent> StreamOllamaAsync(
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var baseUrl = string.IsNullOrWhiteSpace(settings.LocalEndpointUrl) ? "http://127.0.0.1:11434" : settings.LocalEndpointUrl.Trim().TrimEnd('/');
        var model = string.IsNullOrWhiteSpace(settings.LocalModelId) ? "qwen2.5:7b" : settings.LocalModelId.Trim();
        bool useNativeTools = settings.LocalModelSupportsTools && tools.Count > 0;
        bool useTextToolFallback = !settings.LocalModelSupportsTools && tools.Count > 0;

        string effectiveSystem = useTextToolFallback
            ? AppendTextToolInstructions(systemInstruction, tools)
            : systemInstruction;

        var url = $"{baseUrl}/api/chat";
        using var http = CreateHttp(settings.TimeoutSeconds);
        HttpResponseMessage? resp = null;
        try
        {
            var payload = BuildOllamaPayload(model, settings, effectiveSystem, history, tools, useNativeTools);
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
                resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }

            // Small-model automatic fallback when Ollama says the model does not support native tool calling
            if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest && useNativeTools)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                if (errBody.Contains("tool", StringComparison.OrdinalIgnoreCase))
                {
                    resp.Dispose();
                    resp = null;
                    useNativeTools = false;
                    useTextToolFallback = true;
                    effectiveSystem = AppendTextToolInstructions(systemInstruction, tools);

                    var fallbackPayload = BuildOllamaPayload(model, settings, effectiveSystem, history, tools, includeTools: false);
                    using var retryReq = new HttpRequestMessage(HttpMethod.Post, url);
                    retryReq.Content = new StringContent(JsonSerializer.Serialize(fallbackPayload, JsonOpts), Encoding.UTF8, "application/json");
                    resp = await http.SendAsync(retryReq, HttpCompletionOption.ResponseHeadersRead, ct);
                }
                else
                {
                    throw new GeminiApiException($"Ollama (400): {errBody}", 400);
                }
            }

            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                throw new GeminiApiException($"Ollama ({(int)resp.StatusCode}): {errBody}", (int)resp.StatusCode);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var fullText = new StringBuilder();
            bool emittedNativeTool = false;

            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                List<GeminiStreamEvent> parsedEvents;
                try
                {
                    parsedEvents = ParseOllamaLine(trimmed, fullText, out bool gotTool);
                    if (gotTool) emittedNativeTool = true;
                }
                catch (JsonException)
                {
                    continue;
                }

                foreach (var ev in parsedEvents)
                {
                    if (useTextToolFallback && ev.Kind == GeminiStreamEventKind.TextDelta)
                        continue; // Hold back so tool_call blocks aren't dumped verbatim before extraction
                    yield return ev;
                }
            }

            if (useTextToolFallback && !emittedNativeTool && fullText.Length > 0)
            {
                var (cleanedText, extractedCalls) = ExtractTextToolCalls(fullText.ToString(), tools);
                if (!string.IsNullOrWhiteSpace(cleanedText))
                    yield return new GeminiStreamEvent(GeminiStreamEventKind.TextDelta, TextDelta: cleanedText);
                foreach (var tc in extractedCalls)
                    yield return new GeminiStreamEvent(GeminiStreamEventKind.ToolCall, ToolCall: tc);
            }
        }
        finally
        {
            resp?.Dispose();
        }

        yield return new GeminiStreamEvent(GeminiStreamEventKind.Completed);
    }

    private static Dictionary<string, object> BuildOllamaPayload(
        string model,
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        bool includeTools)
    {
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemInstruction))
            messages.Add(new Dictionary<string, object> { ["role"] = "system", ["content"] = systemInstruction });

        foreach (var msg in history)
        {
            if (msg.Role == "function" && !string.IsNullOrEmpty(msg.ToolResponseName))
            {
                messages.Add(new Dictionary<string, object>
                {
                    ["role"] = includeTools ? "tool" : "user",
                    ["content"] = includeTools
                        ? (msg.ToolResponseJson?.GetRawText() ?? "{}")
                        : $"[RESULTADO DA FERRAMENTA {msg.ToolResponseName}]: {msg.ToolResponseJson?.GetRawText() ?? "{}"}"
                });
                continue;
            }

            var role = msg.Role == "model" ? "assistant" : "user";
            var mObj = new Dictionary<string, object>
            {
                ["role"] = role,
                ["content"] = msg.Text ?? string.Empty
            };

            if (role == "user" && settings.LocalModelSupportsVision && msg.Attachments.Count > 0)
            {
                var imgs = msg.Attachments
                    .Where(a => a.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Base64Data)
                    .ToList();
                if (imgs.Count > 0)
                    mObj["images"] = imgs;
            }

            if (includeTools && role == "assistant" && msg.ToolCalls.Count > 0)
            {
                mObj["tool_calls"] = msg.ToolCalls.Select(tc => new Dictionary<string, object>
                {
                    ["function"] = new Dictionary<string, object>
                    {
                        ["name"] = tc.Name,
                        ["arguments"] = tc.Arguments
                    }
                }).ToArray();
            }

            messages.Add(mObj);
        }

        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["stream"] = true,
            ["options"] = new Dictionary<string, object>
            {
                ["temperature"] = settings.Temperature,
                ["num_ctx"] = settings.LocalContextLength
            }
        };

        if (includeTools && tools.Count > 0)
        {
            payload["tools"] = tools.Select(t => new Dictionary<string, object>
            {
                ["type"] = "function",
                ["function"] = new Dictionary<string, object>
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.ParametersSchema
                }
            }).ToArray();
        }

        return payload;
    }

    private static List<GeminiStreamEvent> ParseOllamaLine(string json, StringBuilder fullText, out bool gotTool)
    {
        gotTool = false;
        var events = new List<GeminiStreamEvent>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
            throw new GeminiApiException($"Ollama: {errEl.GetString()}");

        if (root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.Object)
        {
            if (msgEl.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String)
            {
                var delta = cEl.GetString();
                if (!string.IsNullOrEmpty(delta))
                {
                    fullText.Append(delta);
                    events.Add(new GeminiStreamEvent(GeminiStreamEventKind.TextDelta, TextDelta: delta));
                }
            }

            if (msgEl.TryGetProperty("tool_calls", out var tcArr) && tcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcArr.EnumerateArray())
                {
                    if (!tc.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object) continue;
                    var name = fn.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var args = ParseArgumentsElement(fn.TryGetProperty("arguments", out var aEl) ? aEl : null);
                    gotTool = true;
                    events.Add(new GeminiStreamEvent(GeminiStreamEventKind.ToolCall, ToolCall: new GeminiToolCall
                    {
                        Name = name,
                        Arguments = args
                    }));
                }
            }
        }

        bool isDone = root.TryGetProperty("done", out var dEl) && dEl.ValueKind == JsonValueKind.True;
        if (isDone)
        {
            int promptTok = root.TryGetProperty("prompt_eval_count", out var pe) && pe.TryGetInt32(out var pv) ? pv : 0;
            int outTok = root.TryGetProperty("eval_count", out var ee) && ee.TryGetInt32(out var ev) ? ev : 0;
            if (promptTok > 0 || outTok > 0)
            {
                events.Add(new GeminiStreamEvent(
                    GeminiStreamEventKind.Usage,
                    Usage: new GeminiUsageMetadata(promptTok, outTok, 0, promptTok + outTok)));
            }
        }

        return events;
    }

    // ==================== OPENAI-COMPATIBLE (LM Studio, llama.cpp, vLLM, etc.) ====================
    private static string NormalizeOpenAiBaseUrl(string endpointUrl)
    {
        var raw = string.IsNullOrWhiteSpace(endpointUrl) ? "http://127.0.0.1:1234/v1" : endpointUrl.Trim().TrimEnd('/');
        if (raw.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^"/chat/completions".Length].TrimEnd('/');
        if (!raw.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) && !raw.Contains("/v1/", StringComparison.OrdinalIgnoreCase))
            raw += "/v1";
        return raw;
    }

    private async Task<List<GeminiModelInfo>> ListOpenAiModelsAsync(string endpointUrl, string apiKey, int timeoutSeconds, CancellationToken ct)
    {
        var baseUrl = NormalizeOpenAiBaseUrl(endpointUrl);
        try
        {
            using var http = CreateHttp(Math.Min(timeoutSeconds, 20));
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new GeminiApiException($"Servidor OpenAI-Compatível ({(int)resp.StatusCode}): {body}", (int)resp.StatusCode);

            var list = new List<GeminiModelInfo>();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in arr.EnumerateArray())
                {
                    var id = m.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var owned = m.TryGetProperty("owned_by", out var oEl) ? oEl.GetString() ?? "local" : "local";
                    list.Add(new GeminiModelInfo(id, id, $"OpenAI-Compatível • {owned}"));
                }
            }
            return list;
        }
        catch (GeminiApiException) { throw; }
        catch (Exception ex)
        {
            throw new GeminiApiException(
                $"Não foi possível conectar ao servidor OpenAI-Compatível em {baseUrl}. Verifique se LM Studio / llama.cpp está ativo. Detalhe: {ex.Message}",
                inner: ex);
        }
    }

    private async IAsyncEnumerable<GeminiStreamEvent> StreamOpenAiCompatibleAsync(
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var baseUrl = NormalizeOpenAiBaseUrl(settings.LocalEndpointUrl);
        var model = string.IsNullOrWhiteSpace(settings.LocalModelId) ? "local-model" : settings.LocalModelId.Trim();
        var apiKey = settings.GetLocalApiKey();

        bool useNativeTools = settings.LocalModelSupportsTools && tools.Count > 0;
        bool useTextToolFallback = !settings.LocalModelSupportsTools && tools.Count > 0;
        string effectiveSystem = useTextToolFallback
            ? AppendTextToolInstructions(systemInstruction, tools)
            : systemInstruction;

        var url = $"{baseUrl}/chat/completions";
        using var http = CreateHttp(settings.TimeoutSeconds);
        HttpResponseMessage? resp = null;
        try
        {
            var payload = BuildOpenAiPayload(model, settings, effectiveSystem, history, tools, useNativeTools);
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                if (!string.IsNullOrWhiteSpace(apiKey))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
                resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }

            if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest && useNativeTools)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                if (errBody.Contains("tool", StringComparison.OrdinalIgnoreCase) || errBody.Contains("function", StringComparison.OrdinalIgnoreCase))
                {
                    resp.Dispose();
                    resp = null;
                    useNativeTools = false;
                    useTextToolFallback = true;
                    effectiveSystem = AppendTextToolInstructions(systemInstruction, tools);

                    var fallbackPayload = BuildOpenAiPayload(model, settings, effectiveSystem, history, tools, includeTools: false);
                    using var retryReq = new HttpRequestMessage(HttpMethod.Post, url);
                    if (!string.IsNullOrWhiteSpace(apiKey))
                        retryReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    retryReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    retryReq.Content = new StringContent(JsonSerializer.Serialize(fallbackPayload, JsonOpts), Encoding.UTF8, "application/json");
                    resp = await http.SendAsync(retryReq, HttpCompletionOption.ResponseHeadersRead, ct);
                }
                else
                {
                    throw new GeminiApiException($"API Local (400): {errBody}", 400);
                }
            }

            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct);
                throw new GeminiApiException($"API Local ({(int)resp.StatusCode}): {errBody}", (int)resp.StatusCode);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var fullText = new StringBuilder();
            var toolAccum = new Dictionary<int, (string Id, string Name, StringBuilder Args)>();

            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                var data = line[5..].Trim();
                if (data.Length == 0) continue;
                if (data == "[DONE]") break;

                var deltas = ParseOpenAiSseData(data, toolAccum, fullText);
                foreach (var ev in deltas)
                {
                    if (useTextToolFallback && ev.Kind == GeminiStreamEventKind.TextDelta)
                        continue;
                    yield return ev;
                }
            }

            if (toolAccum.Count > 0)
            {
                foreach (var kv in toolAccum.OrderBy(k => k.Key))
                {
                    if (string.IsNullOrWhiteSpace(kv.Value.Name)) continue;
                    var args = ParseJsonArgsString(kv.Value.Args.ToString());
                    yield return new GeminiStreamEvent(GeminiStreamEventKind.ToolCall, ToolCall: new GeminiToolCall
                    {
                        Id = string.IsNullOrWhiteSpace(kv.Value.Id) ? Guid.NewGuid().ToString("N") : kv.Value.Id,
                        Name = kv.Value.Name,
                        Arguments = args
                    });
                }
            }
            else if (useTextToolFallback && fullText.Length > 0)
            {
                var (cleanedText, extractedCalls) = ExtractTextToolCalls(fullText.ToString(), tools);
                if (!string.IsNullOrWhiteSpace(cleanedText))
                    yield return new GeminiStreamEvent(GeminiStreamEventKind.TextDelta, TextDelta: cleanedText);
                foreach (var tc in extractedCalls)
                    yield return new GeminiStreamEvent(GeminiStreamEventKind.ToolCall, ToolCall: tc);
            }
        }
        finally
        {
            resp?.Dispose();
        }

        yield return new GeminiStreamEvent(GeminiStreamEventKind.Completed);
    }

    private static Dictionary<string, object> BuildOpenAiPayload(
        string model,
        GeminiSettings settings,
        string systemInstruction,
        IReadOnlyList<GeminiChatMessage> history,
        IReadOnlyList<GeminiToolDefinition> tools,
        bool includeTools)
    {
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemInstruction))
            messages.Add(new Dictionary<string, object> { ["role"] = "system", ["content"] = systemInstruction });

        // Track last tool call IDs by tool name so OpenAI-compatible tool messages match
        var pendingCallIds = new Dictionary<string, Queue<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var msg in history)
        {
            if (msg.Role == "function" && !string.IsNullOrEmpty(msg.ToolResponseName))
            {
                if (includeTools)
                {
                    string callId = msg.ToolResponseName;
                    if (pendingCallIds.TryGetValue(msg.ToolResponseName, out var q) && q.Count > 0)
                        callId = q.Dequeue();

                    messages.Add(new Dictionary<string, object>
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = callId,
                        ["name"] = msg.ToolResponseName,
                        ["content"] = msg.ToolResponseJson?.GetRawText() ?? "{}"
                    });
                }
                else
                {
                    messages.Add(new Dictionary<string, object>
                    {
                        ["role"] = "user",
                        ["content"] = $"[RESULTADO DA FERRAMENTA {msg.ToolResponseName}]: {msg.ToolResponseJson?.GetRawText() ?? "{}"}"
                    });
                }
                continue;
            }

            var role = msg.Role == "model" ? "assistant" : "user";
            var mObj = new Dictionary<string, object> { ["role"] = role };

            if (role == "user" && settings.LocalModelSupportsVision && msg.Attachments.Any(a => a.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
            {
                var contentParts = new List<object>();
                if (!string.IsNullOrEmpty(msg.Text))
                    contentParts.Add(new Dictionary<string, object> { ["type"] = "text", ["text"] = msg.Text });
                foreach (var att in msg.Attachments.Where(a => a.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                {
                    contentParts.Add(new Dictionary<string, object>
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new Dictionary<string, object> { ["url"] = $"data:{att.MimeType};base64,{att.Base64Data}" }
                    });
                }
                mObj["content"] = contentParts;
            }
            else
            {
                mObj["content"] = msg.Text ?? string.Empty;
            }

            if (includeTools && role == "assistant" && msg.ToolCalls.Count > 0)
            {
                var tcList = new List<object>();
                foreach (var tc in msg.ToolCalls)
                {
                    var id = string.IsNullOrWhiteSpace(tc.Id) ? Guid.NewGuid().ToString("N")[..12] : tc.Id;
                    if (!pendingCallIds.TryGetValue(tc.Name, out var q))
                    {
                        q = new Queue<string>();
                        pendingCallIds[tc.Name] = q;
                    }
                    q.Enqueue(id);

                    tcList.Add(new Dictionary<string, object>
                    {
                        ["id"] = id,
                        ["type"] = "function",
                        ["function"] = new Dictionary<string, object>
                        {
                            ["name"] = tc.Name,
                            ["arguments"] = JsonSerializer.Serialize(tc.Arguments)
                        }
                    });
                }
                mObj["tool_calls"] = tcList;
            }

            messages.Add(mObj);
        }

        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["stream"] = true,
            ["temperature"] = settings.Temperature
        };

        if (includeTools && tools.Count > 0)
        {
            payload["tools"] = tools.Select(t => new Dictionary<string, object>
            {
                ["type"] = "function",
                ["function"] = new Dictionary<string, object>
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.ParametersSchema
                }
            }).ToArray();
        }

        return payload;
    }

    private static List<GeminiStreamEvent> ParseOpenAiSseData(
        string json,
        Dictionary<int, (string Id, string Name, StringBuilder Args)> toolAccum,
        StringBuilder fullText)
    {
        var events = new List<GeminiStreamEvent>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("usage", out var uEl) && uEl.ValueKind == JsonValueKind.Object)
            {
                int p = uEl.TryGetProperty("prompt_tokens", out var pEl) && pEl.TryGetInt32(out var pv) ? pv : 0;
                int c = uEl.TryGetProperty("completion_tokens", out var cEl) && cEl.TryGetInt32(out var cv) ? cv : 0;
                int tot = uEl.TryGetProperty("total_tokens", out var tEl) && tEl.TryGetInt32(out var tv) ? tv : p + c;
                if (p > 0 || c > 0 || tot > 0)
                    events.Add(new GeminiStreamEvent(GeminiStreamEventKind.Usage, Usage: new GeminiUsageMetadata(p, c, 0, tot)));
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return events;

            var first = choices[0];
            if (!first.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                return events;

            if (delta.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
            {
                var txt = contentEl.GetString();
                if (!string.IsNullOrEmpty(txt))
                {
                    fullText.Append(txt);
                    events.Add(new GeminiStreamEvent(GeminiStreamEventKind.TextDelta, TextDelta: txt));
                }
            }

            if (delta.TryGetProperty("tool_calls", out var tcArr) && tcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcArr.EnumerateArray())
                {
                    int idx = tc.TryGetProperty("index", out var iEl) && iEl.TryGetInt32(out var iv) ? iv : 0;
                    if (!toolAccum.TryGetValue(idx, out var state))
                        state = (string.Empty, string.Empty, new StringBuilder());

                    if (tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(idEl.GetString()))
                        state.Id = idEl.GetString()!;

                    if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                    {
                        if (fn.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(nEl.GetString()))
                            state.Name = nEl.GetString()!;
                        if (fn.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.String)
                            state.Args.Append(aEl.GetString());
                    }

                    toolAccum[idx] = state;
                }
            }
        }
        catch (JsonException) { }

        return events;
    }

    // ==================== SMALL-MODEL TEXT TOOL FALLBACK ====================
    private static string AppendTextToolInstructions(string systemInstruction, IReadOnlyList<GeminiToolDefinition> tools)
    {
        var sb = new StringBuilder(systemInstruction);
        sb.AppendLine();
        sb.AppendLine("FORMATO PARA CHAMAR FERRAMENTAS (MODELO COMPACTO):");
        sb.AppendLine("Quando precisar executar uma ação ou consultar dados no LaserIA, responda com um bloco JSON assim:");
        sb.AppendLine("```tool_call");
        sb.AppendLine("{\"name\": \"nome_da_ferramenta\", \"arguments\": {\"parametro\": \"valor\"}}");
        sb.AppendLine("```");
        sb.AppendLine("Ferramentas disponíveis: " + string.Join(", ", tools.Select(t => t.Name)));
        return sb.ToString();
    }

    public static (string CleanedText, List<GeminiToolCall> Calls) ExtractTextToolCalls(
        string text,
        IReadOnlyList<GeminiToolDefinition> allowedTools)
    {
        var allowed = new HashSet<string>(allowedTools.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
        var calls = new List<GeminiToolCall>();
        var matches = TextToolCallBlockRegex.Matches(text);
        if (matches.Count == 0)
            return (text, calls);

        foreach (Match m in matches)
        {
            var json = m.Groups[1].Value.Trim();
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                {
                    var name = nEl.GetString() ?? "";
                    if (!allowed.Contains(name)) continue;
                    var args = ParseArgumentsElement(root.TryGetProperty("arguments", out var aEl) ? aEl : null);
                    calls.Add(new GeminiToolCall { Name = name, Arguments = args });
                }
            }
            catch { }
        }

        var cleaned = TextToolCallBlockRegex.Replace(text, string.Empty).Trim();
        return (cleaned, calls);
    }

    private static Dictionary<string, JsonElement> ParseArgumentsElement(JsonElement? el)
    {
        var args = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (!el.HasValue) return args;

        if (el.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.Value.EnumerateObject())
                args[p.Name] = p.Value.Clone();
        }
        else if (el.Value.ValueKind == JsonValueKind.String)
        {
            return ParseJsonArgsString(el.Value.GetString());
        }
        return args;
    }

    private static Dictionary<string, JsonElement> ParseJsonArgsString(string? raw)
    {
        var args = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return args;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in doc.RootElement.EnumerateObject())
                    args[p.Name] = p.Value.Clone();
            }
        }
        catch { }
        return args;
    }
}
