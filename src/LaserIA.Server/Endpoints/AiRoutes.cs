using System.Text.Json;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Core.Settings;

namespace LaserIA.Server.Endpoints;

internal static class AiRoutes
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/ai/chat-stream", async (HttpContext ctx, LaserAiAgent agent) =>
        {
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";

            string? text = null;
            byte[]? audioBytes = null;
            string? audioMime = null;
            bool includeCam = false;

            if (ctx.Request.HasFormContentType)
            {
                var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                text = form["message"].FirstOrDefault();
                bool.TryParse(form["includeCamera"].FirstOrDefault(), out includeCam);
                var audioFile = form.Files.GetFile("audio");
                if (audioFile != null && audioFile.Length > 0)
                {
                    using var ms = new MemoryStream();
                    await audioFile.CopyToAsync(ms, ctx.RequestAborted);
                    audioBytes = ms.ToArray();
                    audioMime = audioFile.ContentType ?? "audio/webm";
                }
            }
            else
            {
                var dto = await JsonSerializer.DeserializeAsync<ApiRoutes.AiChatDto>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
                text = dto?.Message;
                includeCam = dto?.IncludeCamera ?? false;
            }

            await foreach (var ev in agent.SendMessageStreamAsync(text, audioBytes, audioMime, includeActiveImage: true, includeCameraBed: includeCam, ctx.RequestAborted))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    type = ev.Type.ToString(),
                    text = ev.Text,
                    toolName = ev.ToolName,
                    pendingAction = ev.PendingAction,
                    usage = ev.Usage
                }, JsonOpts);
                await ctx.Response.WriteAsync($"data: {payload}\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        });

        app.MapPost("/api/ai/confirm/{actionId}", async (string actionId, LaserAiAgent agent) =>
            Results.Ok(await agent.ConfirmPendingActionAsync(actionId)));

        app.MapPost("/api/ai/cancel", (LaserAiAgent agent) =>
        {
            agent.CancelPendingAction();
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/ai/usage", (LaserAiAgent agent) => Results.Ok(agent.GetUsageStats()));

        app.MapPost("/api/ai/orchestration", (ApiRoutes.AiOrchestrationDto dto, AppSettings settings, LaserAiAgent agent) =>
        {
            if (dto.ThinkingLevel.HasValue) settings.Gemini.ThinkingLevel = dto.ThinkingLevel.Value;
            if (dto.EnableDualModelOrchestration.HasValue) settings.Gemini.EnableDualModelOrchestration = dto.EnableDualModelOrchestration.Value;
            if (dto.PlannerModelId != null) settings.Gemini.PlannerModelId = dto.PlannerModelId;
            if (dto.ExecutorModelId != null) settings.Gemini.ExecutorModelId = dto.ExecutorModelId;
            if (dto.PlannerThinkingLevel.HasValue) settings.Gemini.PlannerThinkingLevel = dto.PlannerThinkingLevel.Value;
            if (dto.ExecutorThinkingLevel.HasValue) settings.Gemini.ExecutorThinkingLevel = dto.ExecutorThinkingLevel.Value;
            settings.Save();
            return Results.Ok(new { ok = true, usage = agent.GetUsageStats() });
        });

        app.MapPost("/api/ai/reset", (LaserAiAgent agent) =>
        {
            agent.ResetConversation();
            return Results.Ok(new { ok = true, usage = agent.GetUsageStats() });
        });

        app.MapGet("/api/ai/quick-prompts", (AppSettings settings) =>
            Results.Ok(new { items = settings.QuickPrompts }));

        app.MapPost("/api/ai/quick-prompts", (QuickPromptItem dto, AppSettings settings) =>
        {
            var title = (dto.Title ?? string.Empty).Trim();
            var prompt = (dto.Prompt ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(prompt))
                return Results.BadRequest(new { ok = false, error = "Título e prompt são obrigatórios." });

            var icon = string.IsNullOrWhiteSpace(dto.Icon) ? "sparkles" : dto.Icon.Trim().ToLowerInvariant();
            QuickPromptItem saved;
            var existingIdx = !string.IsNullOrWhiteSpace(dto.Id)
                ? settings.QuickPrompts.FindIndex(q => string.Equals(q.Id, dto.Id.Trim(), StringComparison.OrdinalIgnoreCase))
                : -1;

            if (existingIdx >= 0)
            {
                saved = settings.QuickPrompts[existingIdx];
                saved.Title = title;
                saved.Prompt = prompt;
                saved.Icon = icon;
            }
            else
            {
                saved = new QuickPromptItem
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Title = title,
                    Prompt = prompt,
                    Icon = icon
                };
                settings.QuickPrompts.Add(saved);
            }

            settings.Save();
            return Results.Ok(new { ok = true, item = saved, items = settings.QuickPrompts });
        });

        app.MapDelete("/api/ai/quick-prompts/{id}", (string id, AppSettings settings) =>
        {
            var removed = settings.QuickPrompts.RemoveAll(q => string.Equals(q.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) settings.Save();
            return Results.Ok(new { ok = true, deleted = removed, items = settings.QuickPrompts });
        });

        app.MapPost("/api/ai/quick-prompts/reset", (AppSettings settings) =>
        {
            settings.QuickPrompts = AppSettings.CreateDefaultQuickPrompts();
            settings.Save();
            return Results.Ok(new { ok = true, items = settings.QuickPrompts });
        });

        app.MapGet("/api/ai/models", async (IGeminiClient gemini, AppSettings settings, CancellationToken ct) =>
            await ListModelsForSettingsAsync(null, gemini, settings, ct));

        app.MapPost("/api/ai/models", async (ApiRoutes.ListModelsDto dto, IGeminiClient gemini, AppSettings settings, CancellationToken ct) =>
            await ListModelsForSettingsAsync(dto, gemini, settings, ct));

        app.MapGet("/api/ai/system-guide", (string? profile, bool? includeGuide, bool? autoManifest, string? custom, AppSettings settings) =>
        {
            var g = settings.Gemini.CloneWithOverride(settings.Gemini.GetActiveModelId(), settings.Gemini.ThinkingLevel);
            if (!string.IsNullOrWhiteSpace(profile)) g.ProgramGuideProfile = profile;
            if (includeGuide.HasValue) g.IncludeProgramGuide = includeGuide.Value;
            if (autoManifest.HasValue) g.AutoGenerateCapabilityManifest = autoManifest.Value;
            if (custom != null) g.CustomSystemInstructions = custom;
            g.ValidateAndClamp();

            var tools = AiToolRegistry.GetAll();
            var guide = ProgramGuideBuilder.BuildGuide(g, settings.Machine, tools);
            return Results.Ok(new
            {
                guideText = guide,
                estimatedTokens = ProgramGuideBuilder.EstimateTokens(guide),
                toolCount = tools.Count,
                profile = g.ProgramGuideProfile
            });
        });

        app.MapPost("/api/ai/test-key", async (ApiRoutes.TestApiKeyDto dto, IGeminiClient gemini, AppSettings settings, CancellationToken ct) =>
        {
            var testSettings = settings.Gemini.CloneWithOverride(
                string.IsNullOrWhiteSpace(dto.ModelId) ? settings.Gemini.GetActiveModelId() : dto.ModelId.Trim(),
                AiThinkingLevel.Off);
            if (dto.Provider.HasValue) testSettings.Provider = dto.Provider.Value;
            if (!string.IsNullOrWhiteSpace(dto.LocalEndpointUrl)) testSettings.LocalEndpointUrl = dto.LocalEndpointUrl.Trim();
            testSettings.ValidateAndClamp();

            var overrideKey = !string.IsNullOrWhiteSpace(dto.ApiKey) ? dto.ApiKey.Trim()
                : !string.IsNullOrWhiteSpace(dto.LocalApiKey) ? dto.LocalApiKey.Trim() : null;
            try
            {
                var reply = await gemini.TestConnectionForSettingsAsync(testSettings, overrideKey, dto.ModelId, ct);
                return Results.Ok(new { ok = true, reply });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
        });
    }

    private static async Task<IResult> ListModelsForSettingsAsync(ApiRoutes.ListModelsDto? dto, IGeminiClient gemini, AppSettings settings, CancellationToken ct)
    {
        var probe = settings.Gemini.CloneWithOverride(settings.Gemini.GetActiveModelId(), settings.Gemini.ThinkingLevel);
        if (dto?.Provider.HasValue == true) probe.Provider = dto.Provider.Value;
        if (!string.IsNullOrWhiteSpace(dto?.LocalEndpointUrl)) probe.LocalEndpointUrl = dto.LocalEndpointUrl.Trim();
        probe.ValidateAndClamp();

        var overrideKey = !string.IsNullOrWhiteSpace(dto?.ApiKey) ? dto.ApiKey.Trim()
            : !string.IsNullOrWhiteSpace(dto?.LocalApiKey) ? dto.LocalApiKey.Trim() : null;

        if (probe.Provider == AiProviderKind.Gemini && string.IsNullOrWhiteSpace(overrideKey ?? probe.GetApiKey()))
            return Results.Ok(new { models = GeminiClient.GetFallbackModels(), fromApi = false, provider = probe.Provider.ToString() });

        try
        {
            var list = await gemini.ListModelsForSettingsAsync(probe, overrideKey, ct);
            return Results.Ok(new { models = list, fromApi = true, provider = probe.Provider.ToString() });
        }
        catch (Exception ex)
        {
            var fallback = probe.Provider == AiProviderKind.Gemini ? GeminiClient.GetFallbackModels() : new List<GeminiModelInfo>();
            return Results.Ok(new { models = fallback, fromApi = false, provider = probe.Provider.ToString(), warning = ex.Message });
        }
    }
}
