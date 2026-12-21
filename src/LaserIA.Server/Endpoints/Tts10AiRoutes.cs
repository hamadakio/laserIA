using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

internal static class Tts10AiRoutes
{
    public sealed record CheckMaterialDto(string MaterialOrPrompt);
    public sealed record OptimizeSpotDto(string? Material = null);
    public sealed record AutoReworkDto(double CellSizeMm = 4.0, double MinDarknessRatio = 0.25, double PowerBoostFactor = 1.12, double SpeedFactor = 0.85, bool LoadToWorkspace = false);
    public sealed record SemanticPlaceDto(string Instruction, bool InvertDarkMaterial = false, bool ApplyToWorkspace = true);
    public sealed record ObjectCutoutDto(double ClearanceMm = 1.5, bool DarkObjectOnLightBed = true, int CutSpeedMmMin = 240, int CutPowerPct = 95, bool LoadToWorkspace = true);
    public sealed record VisualDoctorDto(string SymptomDescription, string PresetId = "default", string? Base64Photo = null);
    public sealed record LensSampleDto(string PresetId, double ContrastScore01, double MeanBurnLuma, string? Note = null);
    public sealed record CuratePhotoDto(string MaterialName = "MDF 3mm", bool UseAiVision = true);
    public sealed record SketchToLaserDto(string? Base64Photo = null, double TargetWidthMm = 120.0, int ThresholdOffset = 18, bool LoadToWorkspace = true);
    public sealed record ParseOrderDto(string OrderText, double MarginPercent = 120.0, bool UseAi = true);
    public sealed record MockupDto(MockupMaterial Material = MockupMaterial.MdfRaw, int WidthPx = 900, int HeightPx = 680, bool AskAiCaption = false);
    public sealed record Esp32UploadDto(string FileName, string? Host = null, int? Port = null);
    public sealed record Esp32RunDto(string FileName, string? Host = null, int? Port = null);
    public sealed record MicroCalibrateDto(string MaterialName = "Material Novo", string Corner = "BottomLeft", int GridSize = 3, int MinSpeed = 800, int MaxSpeed = 3200, int MinPowerPct = 30, int MaxPowerPct = 90);

    public static void Map(WebApplication app)
    {
        // ==================== 12-MACHINE CATALOG ====================
        app.MapGet("/api/machine/catalog", () => Results.Ok(new { machines = MachineProfileCatalog.GetPopularMachines() }));

        app.MapPost("/api/machine/catalog/apply/{id}", (string id, AppSettings settings, WorkspaceStateService ws) =>
        {
            var entry = MachineProfileCatalog.GetById(id);
            if (entry == null)
                return Results.NotFound(new { ok = false, error = "Máquina não encontrada no catálogo." });

            // Preserve user's financial cost settings and ESP32 host
            var old = settings.Machine;
            var p = entry.Profile;
            p.CurrencySymbol = old.CurrencySymbol;
            p.ElectricityCostPerKwh = old.ElectricityCostPerKwh;
            p.MaterialCostPerM2 = old.MaterialCostPerM2;
            p.MachineHourlyRate = old.MachineHourlyRate;
            p.Esp32Host = old.Esp32Host;
            p.Esp32HttpPort = old.Esp32HttpPort;
            p.ExhaustPostJobSeconds = old.ExhaustPostJobSeconds;
            p.ExhaustOnCommand = old.ExhaustOnCommand;
            p.ExhaustOffCommand = old.ExhaustOffCommand;
            settings.Machine = p;
            settings.Save();
            if (!ws.Document.IsEmpty) ws.Document.RebuildCombinedAndAnalyze(settings.Machine.MaxPwm);
            return Results.Ok(new { ok = true, machine = entry.Profile, description = entry.Description });
        });

        // ==================== PHYSICS SHIELD & MANUAL FOCUS 23mm ====================
        app.MapPost("/api/safety/check-material", (CheckMaterialDto dto, AppSettings settings) =>
        {
            var report = MaterialPhysicsGuard.Evaluate(dto.MaterialOrPrompt, settings.Machine.LaserType);
            return Results.Ok(report);
        });

        app.MapPost("/api/machine/manual-focus/confirm", (MachineController mc) =>
        {
            bool confirmed = mc.ConfirmManualFocusStep();
            return Results.Ok(new { ok = confirmed, message = confirmed ? "Foco manual confirmado — retomando gravação!" : "Nenhuma pausa de foco manual pendente." });
        });

        app.MapPost("/api/cam/optimize-spot", (OptimizeSpotDto dto, WorkspaceStateService ws, AppSettings settings) =>
        {
            var res = SpotAndKinematicsOptimizer.Optimize(ws.GetActiveImageBytes(), dto.Material, settings.Machine);
            return Results.Ok(res);
        });

        // ==================== CLOSED-LOOP VISION ====================
        app.MapPost("/api/camera/auto-rework", (AutoReworkDto dto, CameraStateService cam, WorkspaceStateService ws, AppSettings settings) =>
        {
            var img = cam.GetBestBedViewJpeg();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Nenhuma foto da câmera disponível." });
            var res = AutoReworkAnalyzer.AnalyzeAndGenerateRework(img, ws.Document, settings.Machine.BedWidthMm, settings.Machine.BedHeightMm, dto.CellSizeMm, dto.MinDarknessRatio, dto.PowerBoostFactor, dto.SpeedFactor);
            if (dto.LoadToWorkspace && res.NeedsRework && !string.IsNullOrWhiteSpace(res.ReworkGCode))
                ws.LoadGeneratedGCode(res.ReworkGCode, $"{ws.Document.JobName} (Auto-Rework)");
            return Results.Ok(res);
        });

        app.MapPost("/api/camera/semantic-place", (SemanticPlaceDto dto, CameraStateService cam, WorkspaceStateService ws, AppSettings settings) =>
        {
            var img = cam.GetBestBedViewJpeg();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Nenhuma foto da câmera disponível." });
            var wp = WorkpieceOrientationDetector.DetectPrimaryWorkpiece(img, settings.Machine.BedWidthMm, settings.Machine.BedHeightMm, dto.InvertDarkMaterial);
            if (wp == null) return Results.BadRequest(new { ok = false, error = "Nenhuma peça detectada na mesa." });
            var b = ws.Document.DrawingBounds;
            var placement = WorkpieceOrientationDetector.ComputeSemanticPlacement(wp, dto.Instruction, b.IsValid ? b.Width : 40, b.IsValid ? b.Height : 40);
            if (dto.ApplyToWorkspace && b.IsValid)
            {
                if (Math.Abs(placement.RotateDeg) > 0.5)
                    ws.PositionOrTransformJob(null, null, false, false, null, null, placement.RotateDeg, null);
                ws.PositionOrTransformJob(placement.TargetXMm, placement.TargetYMm, false, false, null, null, null, null);
            }
            return Results.Ok(new { ok = true, workpiece = wp, placement, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/camera/object-to-cutout", (ObjectCutoutDto dto, CameraStateService cam, WorkspaceStateService ws, AppSettings settings) =>
        {
            var img = cam.GetBestBedViewJpeg();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Nenhuma foto da câmera disponível." });
            var res = ObjectToCutoutExtractor.ExtractCutout(img, settings.Machine.BedWidthMm, settings.Machine.BedHeightMm, dto.ClearanceMm, dto.DarkObjectOnLightBed, dto.CutSpeedMmMin, dto.CutPowerPct, settings.Machine.MaxPwm);
            if (dto.LoadToWorkspace && res.Success)
                ws.LoadGeneratedGCode(res.CutGCode, $"Berço Sob Medida (folga {dto.ClearanceMm:0.#}mm)");
            return Results.Ok(res);
        });

        app.MapPost("/api/ai/visual-doctor", async (VisualDoctorDto dto, CameraStateService cam, MachineController mc, MachineVisualDoctor doctor, CancellationToken ct) =>
        {
            byte[]? photo = !string.IsNullOrWhiteSpace(dto.Base64Photo)
                ? Convert.FromBase64String(dto.Base64Photo)
                : cam.GetBestBedViewJpeg();
            var report = await doctor.DiagnoseAsync(photo ?? Array.Empty<byte>(), dto.SymptomDescription, dto.PresetId, mc.GetGrblSettingsSnapshot(), ct);
            return Results.Ok(report);
        });

        app.MapGet("/api/maintenance/lens-health", (string? presetId, LensHealthHistoryService lens) =>
            Results.Ok(lens.AnalyzeTrend(presetId)));

        app.MapPost("/api/maintenance/lens-health/sample", (LensSampleDto dto, LensHealthHistoryService lens) =>
        {
            var sample = lens.RecordSample(dto.PresetId, dto.ContrastScore01, dto.MeanBurnLuma, dto.Note);
            return Results.Ok(new { ok = true, sample, trend = lens.AnalyzeTrend(dto.PresetId) });
        });

        // ==================== CREATIVE AI & COMMERCE ====================
        app.MapPost("/api/ai/curate-photostudio", async (CuratePhotoDto dto, WorkspaceStateService ws, PhotoStudioAutoCurator curator, CancellationToken ct) =>
        {
            var img = ws.GetActiveImageBytes();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Carregue uma imagem primeiro." });
            var res = await curator.CurateAsync(img, dto.MaterialName, dto.UseAiVision, ct);
            ws.ApplyPhotoOptionsAndRefresh(res.PhotoOptions);
            return Results.Ok(res);
        });

        app.MapPost("/api/cam/sketch-to-laser", (SketchToLaserDto dto, CameraStateService cam, WorkspaceStateService ws) =>
        {
            byte[]? img = !string.IsNullOrWhiteSpace(dto.Base64Photo)
                ? Convert.FromBase64String(dto.Base64Photo)
                : (ws.GetActiveImageBytes() ?? cam.GetBestBedViewJpeg());
            if (img == null) return Results.BadRequest(new { ok = false, error = "Envie uma foto do rascunho ou posicione sob a câmera." });
            var res = SketchToLaserConverter.Convert(img, dto.TargetWidthMm, dto.ThresholdOffset);
            if (dto.LoadToWorkspace)
                ws.LoadVectorFile(res.SvgContent, "rascunho_sketch.svg", isDxf: false);
            return Results.Ok(res);
        });

        app.MapPost("/api/ai/parse-order", async (ParseOrderDto dto, OrderToBatchParser parser, CancellationToken ct) =>
        {
            var res = await parser.ParseOrderAsync(dto.OrderText, dto.MarginPercent, dto.UseAi, ct);
            return Results.Ok(res);
        });

        app.MapPost("/api/cam/mockup", async (MockupDto dto, WorkspaceStateService ws, IGeminiClient ai, AppSettings settings, CancellationToken ct) =>
        {
            var png = ProductMockupRenderer.RenderLocalMockupPng(ws.Document, dto.Material, dto.WidthPx, dto.HeightPx);
            string? aiCaption = null;
            if (dto.AskAiCaption && (settings.Gemini.Provider != AiProviderKind.Gemini || !string.IsNullOrWhiteSpace(settings.Gemini.GetApiKey())))
            {
                try
                {
                    var sb = new System.Text.StringBuilder();
                    await foreach (var ev in ai.StreamChatAsync(
                        settings.Gemini,
                        "Escreva uma legenda comercial curta e persuasiva em PT-BR para apresentar este mockup de produto gravado a laser ao cliente no WhatsApp.",
                        new[] { GeminiChatMessage.User($"Material: {dto.Material}. Gere legenda + dica rápida de apresentação/aprovação.", new GeminiMediaAttachment("image/png", Convert.ToBase64String(png))) },
                        Array.Empty<GeminiToolDefinition>(), ct))
                    {
                        if (ev.Kind == GeminiStreamEventKind.TextDelta && ev.TextDelta != null) sb.Append(ev.TextDelta);
                    }
                    aiCaption = sb.ToString().Trim();
                }
                catch { }
            }
            return Results.Ok(new { ok = true, material = dto.Material.ToString(), imageBase64 = Convert.ToBase64String(png), aiCaption });
        });

        // ==================== ESP32 TF CARD & MICRO-CALIBRATION ====================
        app.MapGet("/api/machine/esp32-sd/check", (WorkspaceStateService ws, AppSettings settings) =>
            Results.Ok(Esp32SdCardClient.EvaluateJobWeight(ws.Document, settings.Machine)));

        app.MapGet("/api/machine/esp32-sd/files", async (string? host, int? port, Esp32SdCardClient sd, AppSettings settings, CancellationToken ct) =>
        {
            var files = await sd.ListFilesAsync(host ?? settings.Machine.Esp32Host, port ?? settings.Machine.Esp32HttpPort, ct);
            return Results.Ok(new { ok = true, files });
        });

        app.MapPost("/api/machine/esp32-sd/upload", async (Esp32UploadDto dto, WorkspaceStateService ws, Esp32SdCardClient sd, AppSettings settings, CancellationToken ct) =>
        {
            if (ws.Document.IsEmpty) return Results.BadRequest(new { ok = false, error = "Mesa vazia." });
            var (ok, msg) = await sd.UploadGCodeAsync(dto.Host ?? settings.Machine.Esp32Host, dto.Port ?? settings.Machine.Esp32HttpPort, dto.FileName, ws.Document.ExportGCodeText(), ct);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, error = msg });
        });

        app.MapPost("/api/machine/esp32-sd/run", async (Esp32RunDto dto, MachineController mc, Esp32SdCardClient sd, AppSettings settings, CancellationToken ct) =>
        {
            var (ok, msg) = await sd.StartSdFileAsync(dto.Host ?? settings.Machine.Esp32Host, dto.Port ?? settings.Machine.Esp32HttpPort, dto.FileName, mc, ct);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, error = msg });
        });

        app.MapPost("/api/cam/micro-calibrate", (MicroCalibrateDto dto, WorkspaceStateService ws, AppSettings settings) =>
        {
            var plan = MaterialScientistService.BuildPlan(dto.MaterialName, dto.Corner, settings.Machine, dto.GridSize, dto.MinSpeed, dto.MaxSpeed, dto.MinPowerPct, dto.MaxPowerPct);
            ws.LoadGeneratedGCode(plan.GCode, $"Micro-Calibração {dto.MaterialName} ({plan.FootprintMm:0}mm)");
            return Results.Ok(new { ok = true, plan, snapshot = ws.GetSnapshotInfo() });
        });
    }
}
