using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

internal static class MonitorAndSettingsRoutes
{
    public static void Map(WebApplication app)
    {
        // ==================== MATERIALS & MEMORY ====================
        app.MapGet("/api/materials", (string? q, MaterialLibraryService lib) => Results.Ok(new
        {
            materials = lib.Search(q),
            history = lib.GetRecentHistory(30)
        }));

        app.MapPost("/api/materials", (MaterialPreset preset, MaterialLibraryService lib) => Results.Ok(lib.Upsert(preset)));
        app.MapDelete("/api/materials/{id}", (string id, MaterialLibraryService lib) => Results.Ok(new { deleted = lib.Delete(id) }));

        app.MapPost("/api/materials/feedback", (ApiRoutes.MaterialFeedbackDto dto, MaterialLibraryService lib) =>
        {
            var (entry, updated) = lib.RecordFeedback(dto.MaterialName, dto.Operation, dto.Outcome, dto.UsedSpeed, dto.UsedPowerPct, dto.UsedPasses, dto.Note, dto.AutoAdjust);
            return Results.Ok(new { entry, updatedPreset = updated });
        });

        // ==================== MOBILE MONITOR & NOTIFICATIONS ====================
        app.MapGet("/monitor", () => Results.Redirect("/monitor.html"));

        app.MapGet("/api/monitor/status", (MachineController mc, WorkspaceStateService ws, CameraStateService cam, AppSettings settings, LaserIA.Core.Jobs.LaserHourMeterService meter, VisualSafetySentinel sentinel) =>
        {
            var ip = CameraStateService.GetLocalIpv4();
            return Results.Ok(new
            {
                monitorUrl = $"http://{ip}:{settings.ServerPort}/monitor.html",
                connected = mc.IsConnected,
                transport = mc.ActiveTransportName,
                telemetry = mc.Telemetry,
                progress = mc.CurrentJobProgress,
                recentLines = mc.GetRecentJobLinesSnapshot(),
                jobName = ws.Document.JobName,
                estimatedDuration = ws.Document.EstimatedDuration,
                bedWidthMm = settings.Machine.BedWidthMm,
                bedHeightMm = settings.Machine.BedHeightMm,
                returnToOriginOnComplete = settings.Machine.ReturnToOriginOnJobComplete,
                returnOriginXMm = settings.Machine.ReturnOriginXMm,
                returnOriginYMm = settings.Machine.ReturnOriginYMm,
                pinRequired = !string.IsNullOrWhiteSpace(settings.Notifications.RemoteControlPin),
                cameraHasFrame = cam.GetStatus(settings.ServerPort).HasFrame,
                costEstimate = JobCostCalculator.Calculate(ws.Document, settings.Machine),
                maintenance = meter.GetStatus(),
                sentinelAlert = sentinel.LastAlert,
                manualFocusPrompt = mc.CurrentManualFocusPrompt
            });
        });

        app.MapGet("/api/monitor/preview", (WorkspaceStateService ws, CameraStateService cam, AppSettings settings) =>
        {
            var burnSegs = ws.Document.Segments.Where(s => s.Kind != SegmentKind.Travel).ToList();
            const int maxSegs = 2500;
            var result = new List<object>(Math.Min(burnSegs.Count, maxSegs));
            if (burnSegs.Count <= maxSegs)
            {
                foreach (var s in burnSegs)
                    result.Add(new { x1 = Math.Round(s.X1, 2), y1 = Math.Round(s.Y1, 2), x2 = Math.Round(s.X2, 2), y2 = Math.Round(s.Y2, 2), k = (int)s.Kind });
            }
            else
            {
                double stride = burnSegs.Count / (double)maxSegs;
                for (int i = 0; i < maxSegs; i++)
                {
                    var s = burnSegs[(int)(i * stride)];
                    result.Add(new { x1 = Math.Round(s.X1, 2), y1 = Math.Round(s.Y1, 2), x2 = Math.Round(s.X2, 2), y2 = Math.Round(s.Y2, 2), k = (int)s.Kind });
                }
            }

            return Results.Ok(new
            {
                bedWidthMm = settings.Machine.BedWidthMm,
                bedHeightMm = settings.Machine.BedHeightMm,
                bounds = ws.Document.DrawingBounds,
                cameraHasFrame = cam.GetStatus(settings.ServerPort).HasFrame,
                segments = result
            });
        });

        app.MapPost("/api/monitor/action/{action}", async (string action, HttpRequest req, WorkspaceStateService ws, AppSettings settings) =>
        {
            var expectedPin = (settings.Notifications.RemoteControlPin ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(expectedPin))
            {
                var suppliedPin = req.Headers["X-LaserIA-Pin"].FirstOrDefault()?.Trim() ?? string.Empty;
                if (!string.Equals(expectedPin, suppliedPin, StringComparison.Ordinal))
                    return Results.Json(new { ok = false, error = "PIN de controle inválido." }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (action.ToLowerInvariant() is not ("pause" or "resume" or "stop"))
                return Results.BadRequest(new { ok = false, error = "Ação remota não permitida." });

            await MachineRoutes.ExecuteMachineActionAsync(action, ws);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/monitor/qrcode", (AppSettings settings) =>
        {
            var ip = CameraStateService.GetLocalIpv4();
            var url = $"http://{ip}:{settings.ServerPort}/monitor.html";
            return Results.File(CameraStateService.GenerateQrCodePng(url, 8), "image/png");
        });

        app.MapPost("/api/notifications/test", async (NotificationService notif, CancellationToken ct) =>
        {
            var (ok, message) = await notif.SendTestNotificationAsync(ct);
            return ok ? Results.Ok(new { ok, message }) : Results.BadRequest(new { ok, error = message });
        });

        // ==================== CAMERA WI-FI & CALIBRATION ====================
        app.MapGet("/api/camera/status", (CameraStateService cam, AppSettings settings) =>
            Results.Ok(cam.GetStatus(settings.ServerPort)));

        app.MapGet("/api/camera/qrcode", (CameraStateService cam, AppSettings settings) =>
        {
            var url = cam.GetStatus(settings.ServerPort).MobileCameraUrl;
            return Results.File(CameraStateService.GenerateQrCodePng(url, 8), "image/png");
        });

        app.MapPost("/api/camera/frame", async (HttpRequest req, CameraStateService cam) =>
        {
            using var ms = new MemoryStream();
            if (req.HasFormContentType)
            {
                var form = await req.ReadFormAsync();
                var file = form.Files.FirstOrDefault();
                if (file == null) return Results.BadRequest();
                await file.CopyToAsync(ms);
            }
            else
            {
                await req.Body.CopyToAsync(ms);
            }
            var ip = req.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "mobile";
            cam.UpdateFrame(ms.ToArray(), ip);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/camera/frame.jpg", (bool? raw, CameraStateService cam) =>
        {
            var bytes = raw == true ? cam.GetRawFrameJpeg() : cam.GetBestBedViewJpeg();
            return bytes == null ? Results.NotFound() : Results.File(bytes, "image/jpeg");
        });

        app.MapPost("/api/camera/calibrate", (ApiRoutes.CameraCalibrateDto dto, CameraStateService cam) =>
        {
            cam.SetCalibration(dto.SourcePointsNorm, dto.OverlayOpacity, dto.IsCalibrated);
            return Results.Ok(new { ok = true });
        });

        // ==================== SETTINGS ====================
        app.MapGet("/api/settings", (AppSettings settings) => Results.Ok(new
        {
            serverPort = settings.ServerPort,
            machine = settings.Machine,
            gemini = new
            {
                provider = (int)settings.Gemini.Provider,
                providerName = settings.Gemini.Provider.ToString(),
                hasApiKey = !string.IsNullOrWhiteSpace(settings.Gemini.GetApiKey()),
                modelId = settings.Gemini.ModelId,
                activeModelId = settings.Gemini.GetActiveModelId(),
                localEndpointUrl = settings.Gemini.LocalEndpointUrl,
                localModelId = settings.Gemini.LocalModelId,
                hasLocalApiKey = !string.IsNullOrWhiteSpace(settings.Gemini.GetLocalApiKey()),
                localModelSupportsTools = settings.Gemini.LocalModelSupportsTools,
                localModelSupportsVision = settings.Gemini.LocalModelSupportsVision,
                localContextLength = settings.Gemini.LocalContextLength,
                includeProgramGuide = settings.Gemini.IncludeProgramGuide,
                programGuideProfile = settings.Gemini.ProgramGuideProfile,
                autoGenerateCapabilityManifest = settings.Gemini.AutoGenerateCapabilityManifest,
                customSystemInstructions = settings.Gemini.CustomSystemInstructions,
                temperature = settings.Gemini.Temperature,
                thinkingLevel = (int)settings.Gemini.ThinkingLevel,
                enableDualModelOrchestration = settings.Gemini.EnableDualModelOrchestration,
                plannerModelId = settings.Gemini.PlannerModelId,
                executorModelId = settings.Gemini.ExecutorModelId,
                plannerThinkingLevel = (int)settings.Gemini.PlannerThinkingLevel,
                executorThinkingLevel = (int)settings.Gemini.ExecutorThinkingLevel,
                allowImageVision = settings.Gemini.AllowImageVision,
                allowCameraVision = settings.Gemini.AllowCameraVision,
                voiceAutoSpeakReplies = settings.Gemini.VoiceAutoSpeakReplies,
                enableHybridLocalCloudRouting = settings.Gemini.EnableHybridLocalCloudRouting,
                hybridLocalProvider = (int)settings.Gemini.HybridLocalProvider
            },
            notifications = new
            {
                enableExternalNotifications = settings.Notifications.EnableExternalNotifications,
                provider = settings.Notifications.Provider,
                ntfyServerUrl = settings.Notifications.NtfyServerUrl,
                ntfyTopic = settings.Notifications.NtfyTopic,
                hasTelegramBotToken = !string.IsNullOrWhiteSpace(settings.Notifications.GetTelegramBotToken()),
                telegramChatId = settings.Notifications.TelegramChatId,
                webhookUrl = settings.Notifications.WebhookUrl,
                notifyOnComplete = settings.Notifications.NotifyOnComplete,
                notifyOnAlarm = settings.Notifications.NotifyOnAlarm,
                notifyMilestonePct = settings.Notifications.NotifyMilestonePct,
                hasRemotePin = !string.IsNullOrWhiteSpace(settings.Notifications.RemoteControlPin)
            },
            cameraCalibration = settings.CameraCalibration
        }));

        app.MapPost("/api/settings", (ApiRoutes.SettingsUpdateDto dto, AppSettings settings, WorkspaceStateService ws) =>
        {
            if (dto.Machine != null) settings.Machine = dto.Machine;
            if (dto.Provider.HasValue) settings.Gemini.Provider = dto.Provider.Value;
            if (!string.IsNullOrWhiteSpace(dto.GeminiApiKey)) settings.Gemini.SetApiKey(dto.GeminiApiKey);
            if (!string.IsNullOrWhiteSpace(dto.GeminiModelId)) settings.Gemini.ModelId = dto.GeminiModelId;
            if (dto.LocalEndpointUrl != null) settings.Gemini.LocalEndpointUrl = dto.LocalEndpointUrl;
            if (!string.IsNullOrWhiteSpace(dto.LocalModelId)) settings.Gemini.LocalModelId = dto.LocalModelId;
            if (!string.IsNullOrWhiteSpace(dto.LocalApiKey)) settings.Gemini.SetLocalApiKey(dto.LocalApiKey);
            if (dto.LocalModelSupportsTools.HasValue) settings.Gemini.LocalModelSupportsTools = dto.LocalModelSupportsTools.Value;
            if (dto.LocalModelSupportsVision.HasValue) settings.Gemini.LocalModelSupportsVision = dto.LocalModelSupportsVision.Value;
            if (dto.LocalContextLength.HasValue) settings.Gemini.LocalContextLength = dto.LocalContextLength.Value;
            if (dto.IncludeProgramGuide.HasValue) settings.Gemini.IncludeProgramGuide = dto.IncludeProgramGuide.Value;
            if (!string.IsNullOrWhiteSpace(dto.ProgramGuideProfile)) settings.Gemini.ProgramGuideProfile = dto.ProgramGuideProfile;
            if (dto.AutoGenerateCapabilityManifest.HasValue) settings.Gemini.AutoGenerateCapabilityManifest = dto.AutoGenerateCapabilityManifest.Value;
            if (dto.CustomSystemInstructions != null) settings.Gemini.CustomSystemInstructions = dto.CustomSystemInstructions;
            if (dto.Temperature.HasValue) settings.Gemini.Temperature = dto.Temperature.Value;
            if (dto.ThinkingLevel.HasValue) settings.Gemini.ThinkingLevel = dto.ThinkingLevel.Value;
            if (dto.EnableDualModelOrchestration.HasValue) settings.Gemini.EnableDualModelOrchestration = dto.EnableDualModelOrchestration.Value;
            if (dto.PlannerModelId != null) settings.Gemini.PlannerModelId = dto.PlannerModelId;
            if (dto.ExecutorModelId != null) settings.Gemini.ExecutorModelId = dto.ExecutorModelId;
            if (dto.PlannerThinkingLevel.HasValue) settings.Gemini.PlannerThinkingLevel = dto.PlannerThinkingLevel.Value;
            if (dto.ExecutorThinkingLevel.HasValue) settings.Gemini.ExecutorThinkingLevel = dto.ExecutorThinkingLevel.Value;
            if (dto.AllowImageVision.HasValue) settings.Gemini.AllowImageVision = dto.AllowImageVision.Value;
            if (dto.AllowCameraVision.HasValue) settings.Gemini.AllowCameraVision = dto.AllowCameraVision.Value;
            if (dto.VoiceAutoSpeakReplies.HasValue) settings.Gemini.VoiceAutoSpeakReplies = dto.VoiceAutoSpeakReplies.Value;
            if (dto.EnableHybridLocalCloudRouting.HasValue) settings.Gemini.EnableHybridLocalCloudRouting = dto.EnableHybridLocalCloudRouting.Value;
            if (dto.HybridLocalProvider.HasValue) settings.Gemini.HybridLocalProvider = dto.HybridLocalProvider.Value;

            if (dto.Notifications != null)
            {
                var n = settings.Notifications;
                n.EnableExternalNotifications = dto.Notifications.EnableExternalNotifications;
                if (!string.IsNullOrWhiteSpace(dto.Notifications.Provider)) n.Provider = dto.Notifications.Provider;
                if (dto.Notifications.NtfyServerUrl != null) n.NtfyServerUrl = dto.Notifications.NtfyServerUrl;
                if (dto.Notifications.NtfyTopic != null) n.NtfyTopic = dto.Notifications.NtfyTopic;
                if (!string.IsNullOrWhiteSpace(dto.Notifications.TelegramBotToken)) n.SetTelegramBotToken(dto.Notifications.TelegramBotToken);
                if (dto.Notifications.TelegramChatId != null) n.TelegramChatId = dto.Notifications.TelegramChatId;
                if (dto.Notifications.WebhookUrl != null) n.WebhookUrl = dto.Notifications.WebhookUrl;
                n.NotifyOnComplete = dto.Notifications.NotifyOnComplete;
                n.NotifyOnAlarm = dto.Notifications.NotifyOnAlarm;
                n.NotifyMilestonePct = dto.Notifications.NotifyMilestonePct;
                if (dto.Notifications.RemoteControlPin != null) n.RemoteControlPin = dto.Notifications.RemoteControlPin;
            }

            settings.Save();
            if (!ws.Document.IsEmpty)
                ws.Document.RebuildCombinedAndAnalyze(settings.Machine.MaxPwm);
            return Results.Ok(new { ok = true });
        });
    }
}
