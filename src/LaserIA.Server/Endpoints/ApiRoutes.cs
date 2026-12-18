using System.Text;
using System.Text.Json;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

public static class ApiRoutes
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static void MapLaserIaApis(this WebApplication app)
    {
        // ==================== WORKSPACE & FILES ====================
        app.MapGet("/api/workspace/state", (WorkspaceStateService ws) =>
        {
            var snap = ws.GetSnapshotInfo();
            var segs = ws.Document.Segments;
            // Limit ultra-dense previews gracefully while keeping fidelity
            int step = segs.Count > 45000 ? segs.Count / 45000 : 1;
            var renderSegs = new List<object>(Math.Min(segs.Count, 45000));
            for (int i = 0; i < segs.Count; i += step)
            {
                var s = segs[i];
                renderSegs.Add(new
                {
                    x1 = Math.Round(s.X1, 3),
                    y1 = Math.Round(s.Y1, 3),
                    z1 = Math.Round(s.Z1, 3),
                    x2 = Math.Round(s.X2, 3),
                    y2 = Math.Round(s.Y2, 3),
                    z2 = Math.Round(s.Z2, 3),
                    p = Math.Round(s.Power01, 2),
                    k = (int)s.Kind,
                    c = s.ColorHex
                });
            }

            return Results.Ok(new
            {
                snapshot = snap,
                bedWidthMm = ws.Settings.Machine.BedWidthMm,
                bedHeightMm = ws.Settings.Machine.BedHeightMm,
                cutAroundPolygon = ws.Document.CutAroundPolygon.Select(p => new { x = p.X, y = p.Y }),
                cutAroundPolygons = ws.Document.CutAroundPolygons.Select(poly => poly.Select(p => new { x = p.X, y = p.Y })),
                segments = renderSegs
            });
        });

        app.MapPost("/api/workspace/upload", async (HttpRequest req, WorkspaceStateService ws, LaserAiAgent agent) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "Envie multipart/form-data com arquivo." });
            var form = await req.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Arquivo vazio." });

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();

            if (ext is ".nc" or ".gcode" or ".gc" or ".tap" or ".txt")
            {
                ws.LoadGeneratedGCode(Encoding.UTF8.GetString(bytes), file.FileName);
            }
            else if (ext == ".svg")
            {
                ws.LoadVectorFile(Encoding.UTF8.GetString(bytes), file.FileName, isDxf: false);
            }
            else if (ext == ".dxf")
            {
                ws.LoadVectorFile(Encoding.UTF8.GetString(bytes), file.FileName, isDxf: true);
            }
            else
            {
                ws.LoadActiveImage(bytes, file.FileName, autoBuildInitialEngraving: true);
            }

            agent.NotifyNewFileLoaded(file.FileName);
            return Results.Ok(new { ok = true, fileName = file.FileName, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapGet("/api/workspace/image-preview", (WorkspaceStateService ws) =>
        {
            var png = ws.GetActiveImagePreviewPng();
            return png == null ? Results.NotFound() : Results.File(png, "image/png");
        });

        app.MapGet("/api/workspace/export-gcode", (WorkspaceStateService ws) =>
        {
            var text = ws.Document.ExportGCodeText();
            var name = string.IsNullOrWhiteSpace(ws.Document.JobName) ? "laseria_job.nc" : Path.ChangeExtension(ws.Document.JobName, ".nc");
            return Results.File(Encoding.UTF8.GetBytes(text), "text/plain", name);
        });

        app.MapPost("/api/workspace/transform", async (TransformRequestDto dto, WorkspaceStateService ws) =>
        {
            if (ws.Machine.IsFraming)
                await ws.Machine.CancelFramingAsync();
            ws.PositionOrTransformJob(dto.MoveToX, dto.MoveToY, dto.CenterOnBed, dto.ResetToOrigin, dto.TranslateDx, dto.TranslateDy, dto.RotateDeg, dto.ScaleFactor, dto.TargetWidthMm, dto.TargetHeightMm);
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/workspace/clear", (WorkspaceStateService ws, LaserAiAgent agent) =>
        {
            ws.ClearWorkspace();
            agent.NotifyNewFileLoaded(null);
            return Results.Ok(new { ok = true });
        });

        // ==================== CAM TOOLS (MANUAL DOCK) ====================
        app.MapPost("/api/cam/raster", (RasterJobRequest req, WorkspaceStateService ws) =>
        {
            var res = ws.BuildImageEngraving(req, preserveCutAround: true);
            return Results.Ok(res);
        });

        app.MapPost("/api/cam/photostudio", (PhotoStudioOptions opts, WorkspaceStateService ws) =>
        {
            ws.ApplyPhotoOptionsAndRefresh(opts);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/cam/layers", (List<LaserLayer> layers, WorkspaceStateService ws) =>
        {
            var res = ws.ConfigureSvgLayers(layers);
            return Results.Ok(res);
        });

        app.MapPost("/api/cam/cutaround", (CutAroundConfig cfg, WorkspaceStateService ws) =>
        {
            if (!cfg.Enabled) ws.DisableCutAround();
            else ws.ApplyCutAround(cfg);
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/quickshape", (QuickShapeRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = QuickShapesGenerator.GenerateGCode(req);
            ws.LoadGeneratedGCode(gcode, $"QuickShape {req.Shape}");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/craft", (ParametricCraftRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var cmds = ParametricCraftGenerator.GenerateCommands(req);
            ws.LoadGeneratedCommands(cmds, $"Peça {req.Shape}: {req.Text}");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/jig", (KeychainJigRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = KeychainJigGenerator.GenerateGCode(req);
            ws.LoadGeneratedGCode(gcode, $"Jig {req.GridCols}x{req.GridRows}");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/material-test", (MaterialTestRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = MaterialTestGenerator.GenerateTestGridGCode(req);
            ws.LoadGeneratedGCode(gcode, $"Teste {req.Title}");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/cutting-test", (CuttingTestDto dto, WorkspaceStateService ws) =>
        {
            var gcode = MaterialTestGenerator.GenerateCuttingTestGCode(dto.MinSpeed, dto.MaxSpeed, dto.Steps, dto.PowerPct, dto.Passes, ws.Settings.Machine.MaxPwm);
            ws.LoadGeneratedGCode(gcode, "Teste de Corte");
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/cam/shake-test", (WorkspaceStateService ws) =>
        {
            var gcode = MaterialTestGenerator.GenerateShakeTestGCode(40, 3000, 35, ws.Settings.Machine.MaxPwm);
            ws.LoadGeneratedGCode(gcode, "Teste Mecânico (Shake)");
            return Results.Ok(new { ok = true });
        });

        // ==================== MACHINE & FIRMWARE ====================
        app.MapGet("/api/machine/ports", (AppSettings settings) => Results.Ok(new
        {
            ports = SerialTransport.ListAvailablePorts(),
            firmwares = Enum.GetNames<FirmwareKind>(),
            lastPort = settings.LastConnectionPort,
            lastBaud = settings.LastBaudRate,
            defaultFirmware = settings.Machine.Firmware.ToString()
        }));

        app.MapGet("/api/machine/status", (MachineController mc) => Results.Ok(new
        {
            connected = mc.IsConnected,
            transport = mc.ActiveTransportName,
            telemetry = mc.Telemetry,
            progress = mc.CurrentJobProgress,
            console = mc.GetConsoleSnapshot(),
            grblSettings = mc.GetGrblSettingsSnapshot()
        }));

        app.MapPost("/api/machine/connect", async (ConnectRequestDto dto, MachineController mc, AppSettings settings) =>
        {
            try
            {
                IMachineTransport transport = dto.Mode?.ToLowerInvariant() switch
                {
                    "serial" => new SerialTransport(dto.PortOrHost ?? "COM3", dto.BaudRate > 0 ? dto.BaudRate : 115200),
                    "telnet" => new TelnetTransport(dto.PortOrHost ?? "192.168.4.1", dto.Port > 0 ? dto.Port : 23),
                    "websocket" or "esp8266" => new Esp8266WebSocketTransport(dto.PortOrHost ?? "192.168.4.1"),
                    _ => new VirtualGrblEmulatorTransport()
                };

                var fw = Enum.TryParse<FirmwareKind>(dto.Firmware, true, out var parsedFw) ? parsedFw : settings.Machine.Firmware;
                await mc.ConnectAsync(transport, fw);
                settings.LastConnectionPort = dto.PortOrHost ?? "EMULATOR";
                if (dto.BaudRate > 0) settings.LastBaudRate = dto.BaudRate;
                settings.Save();
                return Results.Ok(new { ok = true, transport = mc.ActiveTransportName });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
        });

        app.MapPost("/api/machine/disconnect", async (MachineController mc) =>
        {
            await mc.DisconnectAsync();
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/jog", async (JogDto dto, MachineController mc) =>
        {
            await mc.JogAsync(dto.Dx, dto.Dy, dto.Dz, dto.Feed > 0 ? dto.Feed : 2000);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/command", async (RawCommandDto dto, MachineController mc) =>
        {
            await mc.SendImmediateCommandAsync(dto.Command);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/action/{action}", async (string action, WorkspaceStateService ws, SafetyGate gate) =>
        {
            switch (action.ToLowerInvariant())
            {
                case "home": await ws.Machine.HomeAsync(); break;
                case "unlock": await ws.Machine.UnlockAsync(); break;
                case "origin": await ws.Machine.SetOriginZeroAsync(); break;
                case "goorigin": await ws.Machine.SendImmediateCommandAsync("G90\nM5 S0\nG0 X0 Y0"); break;
                case "gocenter":
                {
                    var b = ws.Document.DrawingBounds;
                    if (b.IsValid)
                        await ws.Machine.SendImmediateCommandAsync($"G90\nM5 S0\nG0 X{b.CenterX.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} Y{b.CenterY.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
                    break;
                }
                case "framing":
                {
                    var autoMode = ws.Document.HasCutAround &&
                        ws.Document.CutAroundConfig.Shape is CutAroundShape.Circle or CutAroundShape.Ellipse or CutAroundShape.Contour
                        ? FramingMode.RubberBand
                        : FramingMode.BoundingBox;
                    var f = FramingGenerator.GenerateFramingGCode(
                        ws.Document, autoMode,
                        ws.Settings.Machine.DefaultFramingSpeed,
                        ws.Settings.Machine.DefaultFramingPowerS,
                        ws.Settings.Machine.MaxPwm,
                        1,
                        ws.Machine.Telemetry.WorkX,
                        ws.Machine.Telemetry.WorkY);
                    await ws.Machine.StartFramingAsync(f);
                    break;
                }
                case "framing-box":
                {
                    var f = FramingGenerator.GenerateFramingGCode(
                        ws.Document, FramingMode.BoundingBox,
                        ws.Settings.Machine.DefaultFramingSpeed,
                        ws.Settings.Machine.DefaultFramingPowerS,
                        ws.Settings.Machine.MaxPwm,
                        1,
                        ws.Machine.Telemetry.WorkX,
                        ws.Machine.Telemetry.WorkY);
                    await ws.Machine.StartFramingAsync(f);
                    break;
                }
                case "framing-contour":
                {
                    var f = FramingGenerator.GenerateFramingGCode(
                        ws.Document, FramingMode.RubberBand,
                        ws.Settings.Machine.DefaultFramingSpeed,
                        ws.Settings.Machine.DefaultFramingPowerS,
                        ws.Settings.Machine.MaxPwm,
                        1,
                        ws.Machine.Telemetry.WorkX,
                        ws.Machine.Telemetry.WorkY);
                    await ws.Machine.StartFramingAsync(f);
                    break;
                }
                case "start":
                    await ws.Machine.StartStreamingAsync(ws.Document.GetExecutableLines(), StreamingMode.Buffered);
                    break;
                case "pause": await ws.Machine.PauseJobAsync(); break;
                case "resume": await ws.Machine.ResumeJobAsync(); break;
                case "stop": await ws.Machine.EmergencyStopAsync(); break;
                default: return Results.BadRequest(new { error = "Ação desconhecida." });
            }
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/override", async (OverrideDto dto, MachineController mc) =>
        {
            await mc.SendOverrideAsync(dto.Target, dto.Delta);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/machine/grbl-settings", async (MachineController mc) =>
        {
            var data = await mc.ReadGrblSettingsAsync();
            return Results.Ok(data);
        });

        app.MapPost("/api/machine/grbl-settings", async (GrblSettingWriteDto dto, MachineController mc) =>
        {
            await mc.WriteGrblSettingAsync(dto.Key, dto.Value);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/machine/wifi-scan", async (CancellationToken ct) =>
        {
            var list = await WifiDiscoveryService.ScanLocalNetworkAsync(ct);
            return Results.Ok(list);
        });

        app.MapPost("/api/machine/rotary-calc", (RotaryCalcDto dto, MachineController mc) =>
        {
            var settings = mc.GetGrblSettingsSnapshot();
            double orig101 = settings.TryGetValue(101, out var v) ? v : 80.0;
            var res = RotaryCalculator.Calculate(dto.Mechanism, dto.ObjectDiameterMm, dto.RollerDiameterMm, dto.MotorStepsPerRev, dto.GearRatio, orig101);
            return Results.Ok(res);
        });

        // ==================== MATERIALS & MEMORY ====================
        app.MapGet("/api/materials", (string? q, MaterialLibraryService lib) => Results.Ok(new
        {
            materials = lib.Search(q),
            history = lib.GetRecentHistory(30)
        }));

        app.MapPost("/api/materials", (MaterialPreset preset, MaterialLibraryService lib) => Results.Ok(lib.Upsert(preset)));
        app.MapDelete("/api/materials/{id}", (string id, MaterialLibraryService lib) => Results.Ok(new { deleted = lib.Delete(id) }));

        app.MapPost("/api/materials/feedback", (MaterialFeedbackDto dto, MaterialLibraryService lib) =>
        {
            var (entry, updated) = lib.RecordFeedback(dto.MaterialName, dto.Operation, dto.Outcome, dto.UsedSpeed, dto.UsedPowerPct, dto.UsedPasses, dto.Note, dto.AutoAdjust);
            return Results.Ok(new { entry, updatedPreset = updated });
        });

        // ==================== CAMERA WI-FI & CALIBRATION ====================
        app.MapGet("/api/camera/status", (CameraStateService cam, AppSettings settings) =>
            Results.Ok(cam.GetStatus(settings.ServerPort)));

        app.MapGet("/api/camera/qrcode", (CameraStateService cam, AppSettings settings) =>
        {
            var url = cam.GetStatus(settings.ServerPort).MobileCameraUrl;
            var png = CameraStateService.GenerateQrCodePng(url, 8);
            return Results.File(png, "image/png");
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

        app.MapPost("/api/camera/calibrate", (CameraCalibrateDto dto, CameraStateService cam) =>
        {
            cam.SetCalibration(dto.SourcePointsNorm, dto.OverlayOpacity, dto.IsCalibrated);
            return Results.Ok(new { ok = true });
        });

        // ==================== AI COPILOT (GEMINI STREAMING) ====================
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
                var dto = await JsonSerializer.DeserializeAsync<AiChatDto>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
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
        {
            var res = await agent.ConfirmPendingActionAsync(actionId);
            return Results.Ok(res);
        });

        app.MapPost("/api/ai/cancel", (LaserAiAgent agent) =>
        {
            agent.CancelPendingAction();
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/ai/usage", (LaserAiAgent agent) => Results.Ok(agent.GetUsageStats()));

        app.MapPost("/api/ai/orchestration", (AiOrchestrationDto dto, AppSettings settings, LaserAiAgent agent) =>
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

        app.MapGet("/api/ai/models", async (IGeminiClient gemini, AppSettings settings, CancellationToken ct) =>
            await ListModelsForKeyAsync(null, gemini, settings, ct));

        app.MapPost("/api/ai/models", async (ListModelsDto dto, IGeminiClient gemini, AppSettings settings, CancellationToken ct) =>
            await ListModelsForKeyAsync(dto.ApiKey, gemini, settings, ct));

        app.MapPost("/api/ai/test-key", async (TestApiKeyDto dto, IGeminiClient gemini, AppSettings settings, CancellationToken ct) =>
        {
            var key = string.IsNullOrWhiteSpace(dto.ApiKey) ? settings.Gemini.GetApiKey() : dto.ApiKey.Trim();
            var model = string.IsNullOrWhiteSpace(dto.ModelId) ? settings.Gemini.ModelId : dto.ModelId.Trim();
            try
            {
                var reply = await gemini.TestConnectionAsync(key, model, 30, ct);
                return Results.Ok(new { ok = true, reply });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
        });

        // ==================== SETTINGS ====================
        app.MapGet("/api/settings", (AppSettings settings) => Results.Ok(new
        {
            serverPort = settings.ServerPort,
            machine = settings.Machine,
            gemini = new
            {
                hasApiKey = !string.IsNullOrWhiteSpace(settings.Gemini.GetApiKey()),
                modelId = settings.Gemini.ModelId,
                temperature = settings.Gemini.Temperature,
                thinkingLevel = (int)settings.Gemini.ThinkingLevel,
                enableDualModelOrchestration = settings.Gemini.EnableDualModelOrchestration,
                plannerModelId = settings.Gemini.PlannerModelId,
                executorModelId = settings.Gemini.ExecutorModelId,
                plannerThinkingLevel = (int)settings.Gemini.PlannerThinkingLevel,
                executorThinkingLevel = (int)settings.Gemini.ExecutorThinkingLevel,
                allowImageVision = settings.Gemini.AllowImageVision,
                allowCameraVision = settings.Gemini.AllowCameraVision,
                voiceAutoSpeakReplies = settings.Gemini.VoiceAutoSpeakReplies
            },
            cameraCalibration = settings.CameraCalibration
        }));

        app.MapPost("/api/settings", (SettingsUpdateDto dto, AppSettings settings, WorkspaceStateService ws) =>
        {
            if (dto.Machine != null) settings.Machine = dto.Machine;
            if (!string.IsNullOrWhiteSpace(dto.GeminiApiKey)) settings.Gemini.SetApiKey(dto.GeminiApiKey);
            if (!string.IsNullOrWhiteSpace(dto.GeminiModelId)) settings.Gemini.ModelId = dto.GeminiModelId;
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

            settings.Save();
            if (!ws.Document.IsEmpty)
                ws.Document.RebuildCombinedAndAnalyze(settings.Machine.MaxPwm);
            return Results.Ok(new { ok = true });
        });
    }

    public sealed record TransformRequestDto(double? MoveToX, double? MoveToY, bool CenterOnBed, bool ResetToOrigin, double? TranslateDx, double? TranslateDy, double? RotateDeg, double? ScaleFactor, double? TargetWidthMm = null, double? TargetHeightMm = null);
    public sealed record CuttingTestDto(int MinSpeed, int MaxSpeed, int Steps, int PowerPct, int Passes);
    public sealed record ConnectRequestDto(string? Mode, string? PortOrHost, int Port, int BaudRate, string? Firmware);
    public sealed record JogDto(double Dx, double Dy, double Dz, int Feed);
    public sealed record RawCommandDto(string Command);
    public sealed record OverrideDto(string Target, int Delta);
    public sealed record GrblSettingWriteDto(int Key, double Value);
    public sealed record RotaryCalcDto(RotaryMechanism Mechanism, double ObjectDiameterMm, double RollerDiameterMm, double MotorStepsPerRev, double GearRatio);
    public sealed record MaterialFeedbackDto(string MaterialName, string Operation, FeedbackOutcome Outcome, int UsedSpeed, int UsedPowerPct, int UsedPasses, string Note, bool AutoAdjust = true);
    public sealed record CameraCalibrateDto(double[] SourcePointsNorm, double OverlayOpacity, bool IsCalibrated = true);
    public sealed record AiChatDto(string? Message, bool IncludeCamera);
    public sealed record TestApiKeyDto(string? ApiKey, string? ModelId);
    public sealed record ListModelsDto(string? ApiKey);
    public sealed record AiOrchestrationDto(
        AiThinkingLevel? ThinkingLevel = null,
        bool? EnableDualModelOrchestration = null,
        string? PlannerModelId = null,
        string? ExecutorModelId = null,
        AiThinkingLevel? PlannerThinkingLevel = null,
        AiThinkingLevel? ExecutorThinkingLevel = null);
    public sealed record SettingsUpdateDto(
        MachineProfile? Machine,
        string? GeminiApiKey,
        string? GeminiModelId,
        double? Temperature,
        bool? AllowImageVision,
        bool? AllowCameraVision,
        bool? VoiceAutoSpeakReplies,
        AiThinkingLevel? ThinkingLevel = null,
        bool? EnableDualModelOrchestration = null,
        string? PlannerModelId = null,
        string? ExecutorModelId = null,
        AiThinkingLevel? PlannerThinkingLevel = null,
        AiThinkingLevel? ExecutorThinkingLevel = null);

    private static async Task<IResult> ListModelsForKeyAsync(string? overrideKey, IGeminiClient gemini, AppSettings settings, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(overrideKey) ? settings.Gemini.GetApiKey() : overrideKey.Trim();
        if (string.IsNullOrWhiteSpace(key))
            return Results.Ok(new { models = GeminiClient.GetFallbackModels(), fromApi = false });

        try
        {
            var list = await gemini.ListModelsAsync(key, settings.Gemini.TimeoutSeconds, ct);
            return Results.Ok(new { models = list, fromApi = true });
        }
        catch (Exception ex)
        {
            return Results.Ok(new { models = GeminiClient.GetFallbackModels(), fromApi = false, warning = ex.Message });
        }
    }
}
