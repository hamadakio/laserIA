using LaserIA.AI.Agent;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.Jobs;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

internal static class AdvancedRoutes
{
    public sealed record RotaryProfileToggleDto(bool EnableRotary, RotaryProfileSettings? Settings = null);
    public sealed record RotaryTransformDto(
        double DiameterLargeMm = 75.0,
        double DiameterSmallMm = 75.0,
        double ConeLengthMm = 120.0,
        double SplitStripWidthMm = 0.0,
        bool TranslateToFourthAxisA = false,
        bool AxisAInDegrees = true,
        double FullWrapOverlapMm = 0.15);
    public sealed record BatchCodeDto(
        string Kind, // qr | pix | wifi | barcode | serial
        string? Payload = null,
        string? PixKey = null,
        string? MerchantName = null,
        string? MerchantCity = null,
        decimal? Amount = null,
        string? WifiSsid = null,
        string? WifiPassword = null,
        string? WifiAuth = "WPA",
        double OriginXMm = 10.0,
        double OriginYMm = 10.0,
        double SizeMm = 35.0,
        double HeightMm = 18.0,
        int SpeedMmMin = 2400,
        int PowerPct = 55,
        bool IncludeLabel = true);
    public sealed record MaintenanceResetDto(string? Note = null);
    public sealed record PassThroughDto(double? UsableBedHeightMm = null, double MarginMm = 10.0, int RegistrationPowerPct = 35);
    public sealed record ScrapDetectDto(int BrightnessThreshold = 0, bool InvertMaterialDark = false, double MinAreaMm2 = 200.0);
    public sealed record ScrapPlaceDto(double MarginMm = 3.0, bool AllowRotate90 = true, int BrightnessThreshold = 0, bool InvertMaterialDark = false);
    public sealed record PrintCutMarkDto(double X, double Y);
    public sealed record PrintCutAlignDto(List<PrintCutMarkDto> DesignMarks, List<PrintCutMarkDto>? ObservedMarks = null, bool AutoDetectFromCamera = true, bool ApplyToWorkspace = true);
    public sealed record InlayApiDto(double KerfMm = 0.15, double ToleranceMm = 0.0, bool MirrorMaleInsert = true, bool IncludePocketFillOnFemale = false, double SpacingMm = 12.0, int CutSpeedMmMin = 220, int CutPowerPct = 95, int Passes = 1);
    public sealed record SlicerApiDto(string FileName, string Base64Data, SliceMode Mode = SliceMode.StackedLayers, double MaterialThicknessMm = 3.0, double KerfMm = 0.1, double TargetHeightMm = 0.0, int WaffleCountX = 5, int WaffleCountY = 5, bool AddAlignmentPinHoles = true, bool EngraveAssemblyNumbers = true);

    public static void Map(WebApplication app)
    {
        // ==================== WAVE 1: ROTARY PRO ====================
        app.MapGet("/api/machine/rotary/profile", (AppSettings settings) => Results.Ok(new
        {
            rotary = settings.Rotary,
            fullWrapWidthMm = RotaryCalculator.ComputeFullWrapWidthMm(settings.Rotary.DiameterLargeMm, settings.Rotary.FullWrapOverlapMm)
        }));

        app.MapPost("/api/machine/rotary/profile", async (RotaryProfileToggleDto dto, AppSettings settings, MachineController mc, RotaryProfileService svc, CancellationToken ct) =>
        {
            if (dto.Settings != null)
            {
                var backup = settings.Rotary.BackupFlatGrblParams;
                bool wasActive = settings.Rotary.IsRotaryActive;
                settings.Rotary = dto.Settings.Clone();
                if (wasActive && settings.Rotary.BackupFlatGrblParams.Count == 0)
                    settings.Rotary.BackupFlatGrblParams = backup;
                settings.Rotary.ValidateAndClamp();
            }

            RotaryProfileSwitchResult res;
            if (dto.EnableRotary)
                res = await svc.ActivateRotaryProfileAsync(mc, settings.Rotary, ct);
            else
                res = await svc.RestoreFlatProfileAsync(mc, settings.Rotary, ct);

            settings.Save();
            return res.Success
                ? Results.Ok(res)
                : Results.BadRequest(res);
        });

        app.MapPost("/api/machine/rotary/frame-centerline", async (WorkspaceStateService ws) =>
        {
            if (ws.Document.IsEmpty)
                return Results.BadRequest(new { ok = false, error = "Carregue um trabalho antes do framing de linha central." });

            var f = FramingGenerator.GenerateFramingGCode(
                ws.Document, FramingMode.RotaryCenterline,
                ws.Settings.Machine.DefaultFramingSpeed,
                ws.Settings.Machine.DefaultFramingPowerS,
                ws.Settings.Machine.MaxPwm, 1);
            await ws.Machine.StartFramingAsync(f);
            return Results.Ok(new { ok = true, mode = "RotaryCenterline" });
        });

        app.MapPost("/api/cam/rotary/transform", (RotaryTransformDto dto, WorkspaceStateService ws, AppSettings settings) =>
        {
            if (ws.Document.IsEmpty)
                return Results.BadRequest(new { ok = false, error = "Nenhum trabalho carregado para transformar." });

            string gcode = ws.Document.ExportGCodeText();
            double d1 = dto.DiameterLargeMm;
            double d2 = dto.DiameterSmallMm;
            double fullWrap = RotaryCalculator.ComputeFullWrapWidthMm(d1, dto.FullWrapOverlapMm);

            if (Math.Abs(d1 - d2) >= 0.05)
                gcode = RotaryGeometryEngine.ApplyConeWarpToGCode(ws.Document, d1, d2, dto.ConeLengthMm);

            if (dto.SplitStripWidthMm >= 0.5)
            {
                var tempDoc = new LaserIA.Core.GCode.GCodeDocument();
                tempDoc.LoadBaseCommands(LaserIA.Core.GCode.GCodeParser.ParseLines(gcode.Split('\n')), "ConeTemp", settings.Machine.MaxPwm);
                gcode = RotaryGeometryEngine.ApplySplitMarking(tempDoc, dto.SplitStripWidthMm);
            }

            if (dto.TranslateToFourthAxisA)
            {
                var tempDoc = new LaserIA.Core.GCode.GCodeDocument();
                tempDoc.LoadBaseCommands(LaserIA.Core.GCode.GCodeParser.ParseLines(gcode.Split('\n')), "AxisATemp", settings.Machine.MaxPwm);
                gcode = RotaryProfileService.TranslateDocumentToFourthAxisA(tempDoc, (d1 + d2) * 0.5, dto.AxisAInDegrees);
            }

            ws.LoadGeneratedGCode(gcode, $"{ws.Document.JobName} (Rotativo)");
            settings.Rotary.DiameterLargeMm = d1;
            settings.Rotary.DiameterSmallMm = d2;
            settings.Rotary.ConeLengthMm = dto.ConeLengthMm;
            settings.Rotary.SplitStripWidthMm = dto.SplitStripWidthMm;
            settings.Rotary.FullWrapOverlapMm = dto.FullWrapOverlapMm;
            settings.Rotary.UseFourthAxisA = dto.TranslateToFourthAxisA;
            settings.Rotary.AxisAInDegrees = dto.AxisAInDegrees;
            settings.Save();

            return Results.Ok(new { ok = true, fullWrapWidthMm = fullWrap, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/defocus-test", (MaterialTestGenerator.DefocusTestRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = MaterialTestGenerator.GenerateDefocusSpeedMatrixGCode(req);
            ws.LoadGeneratedGCode(gcode, $"Teste Desfoque Z x Vel ({req.Columns}x{req.Rows})");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        // ==================== WAVE 2: STRUCTURAL, STAMP & CODES ====================
        app.MapPost("/api/cam/box-generator", (BoxGeneratorRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var res = BoxFingerJointGenerator.Generate(req);
            ws.LoadGeneratedGCode(res.GCode, $"Caixa {req.Style} ({req.InnerWidthMm:0}x{req.InnerDepthMm:0}x{req.InnerHeightMm:0}mm)");
            return Results.Ok(new { ok = true, res.PanelCount, res.TotalLayoutWidthMm, res.TotalLayoutHeightMm, res.PanelNames, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/living-hinge", (LivingHingeRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var res = LivingHingeGenerator.Generate(req);
            ws.LoadGeneratedGCode(res.GCode, $"Living Hinge ({req.Pattern})");
            return Results.Ok(new { ok = true, res.MinBendRadiusMm, res.IsBendRadiusSafe, res.WarningMessage, res.CutSegmentCount, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/puzzle", (JigsawRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = PuzzleAndMandalaGenerator.GenerateJigsawGCode(req);
            ws.LoadGeneratedGCode(gcode, $"Quebra-Cabeça {req.Cols}x{req.Rows}");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/mandala-pins", (MandalaPinRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = PuzzleAndMandalaGenerator.GenerateMandalaPinHolesGCode(req);
            ws.LoadGeneratedGCode(gcode, $"Pinos-Guia Mandala ({req.PinCount}x Ø{req.PinDiameterMm:0.#}mm)");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/inlay", (InlayApiDto dto, WorkspaceStateService ws) =>
        {
            var b = ws.Document.DrawingBounds;
            var polys = ws.Document.CutAroundPolygons.Count > 0
                ? ws.Document.CutAroundPolygons.Select(p => p.ToList()).ToList()
                : (b.IsValid ? new List<List<(double X, double Y)>> { FramingGenerator.BuildBoundingBoxPoly(b) } : new());

            if (polys.Count == 0)
                return Results.BadRequest(new { ok = false, error = "Carregue uma peça ou gere um contorno antes do Auto-Inlay." });

            var res = InlayGenerator.Generate(new InlayRequest
            {
                Polygons = polys,
                KerfMm = dto.KerfMm,
                ToleranceMm = dto.ToleranceMm,
                MirrorMaleInsert = dto.MirrorMaleInsert,
                IncludePocketFillOnFemale = dto.IncludePocketFillOnFemale,
                SpacingMm = dto.SpacingMm,
                CutSpeedMmMin = dto.CutSpeedMmMin,
                CutPowerPct = dto.CutPowerPct,
                Passes = dto.Passes,
                MaxPwm = ws.Settings.Machine.MaxPwm
            });
            ws.LoadGeneratedGCode(res.CombinedGCode, $"Auto-Inlay (Kerf {dto.KerfMm:0.##}mm)");
            return Results.Ok(new { ok = true, femaleGCode = res.FemaleGCode, maleGCode = res.MaleGCode, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/stamp-ramp", (StampRampRequest req, WorkspaceStateService ws) =>
        {
            var imgBytes = ws.GetActiveImageBytes();
            if (imgBytes == null || imgBytes.Length == 0)
                return Results.BadRequest(new { ok = false, error = "Carregue uma imagem para gerar o carimbo em Modo Rampa." });

            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var res = StampRampGenerator.Generate(imgBytes, req);
            ws.LoadGeneratedGCode(res.GCode, $"Carimbo Rampa ({res.WidthMm:0}x{res.HeightMm:0}mm)");
            return Results.Ok(new { ok = true, res.WidthMm, res.HeightMm, previewBase64 = Convert.ToBase64String(res.PreviewPngBytes), snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/batch-code", (BatchCodeDto dto, WorkspaceStateService ws) =>
        {
            string kind = (dto.Kind ?? "qr").Trim().ToLowerInvariant();
            string gcode;
            string name;
            if (kind == "pix")
            {
                var payload = BatchCodeGenerator.BuildPixPayload(dto.PixKey ?? "", dto.MerchantName ?? "LOJA", dto.MerchantCity ?? "BRASIL", dto.Amount);
                gcode = BatchCodeGenerator.GenerateVectorQrGCode(payload, dto.OriginXMm, dto.OriginYMm, dto.SizeMm, dto.SpeedMmMin, dto.PowerPct, ws.Settings.Machine.MaxPwm);
                name = $"QR Pix ({dto.SizeMm:0}mm)";
            }
            else if (kind == "wifi")
            {
                var payload = BatchCodeGenerator.BuildWifiPayload(dto.WifiSsid ?? "", dto.WifiPassword ?? "", dto.WifiAuth ?? "WPA");
                gcode = BatchCodeGenerator.GenerateVectorQrGCode(payload, dto.OriginXMm, dto.OriginYMm, dto.SizeMm, dto.SpeedMmMin, dto.PowerPct, ws.Settings.Machine.MaxPwm);
                name = $"QR Wi-Fi ({dto.WifiSsid})";
            }
            else if (kind == "barcode")
            {
                gcode = BatchCodeGenerator.GenerateCode128BarcodeGCode(dto.Payload ?? "123456", dto.OriginXMm, dto.OriginYMm, dto.SizeMm, dto.HeightMm, dto.SpeedMmMin, dto.PowerPct, ws.Settings.Machine.MaxPwm, dto.IncludeLabel);
                name = $"Barcode ({dto.Payload})";
            }
            else
            {
                gcode = BatchCodeGenerator.GenerateVectorQrGCode(dto.Payload ?? "https://laseria.local", dto.OriginXMm, dto.OriginYMm, dto.SizeMm, dto.SpeedMmMin, dto.PowerPct, ws.Settings.Machine.MaxPwm);
                name = $"QR Code ({dto.SizeMm:0}mm)";
            }

            ws.LoadGeneratedGCode(gcode, name);
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        // ==================== WAVE 3: 3D SLICER & NESTING ====================
        app.MapPost("/api/cam/slice-3d", (SlicerApiDto dto, WorkspaceStateService ws) =>
        {
            byte[] bytes = Convert.FromBase64String(dto.Base64Data);
            var req = new Slicer3DRequest
            {
                Mode = dto.Mode,
                MaterialThicknessMm = dto.MaterialThicknessMm,
                KerfMm = dto.KerfMm,
                TargetHeightMm = dto.TargetHeightMm,
                WaffleCountX = dto.WaffleCountX,
                WaffleCountY = dto.WaffleCountY,
                AddAlignmentPinHoles = dto.AddAlignmentPinHoles,
                EngraveAssemblyNumbers = dto.EngraveAssemblyNumbers,
                SheetWidthMm = ws.Settings.Machine.BedWidthMm,
                SheetHeightMm = ws.Settings.Machine.BedHeightMm,
                MaxPwm = ws.Settings.Machine.MaxPwm
            };
            var res = StlObjSlicer.Slice(bytes, dto.FileName, req);
            ws.LoadGeneratedGCode(res.GCode, $"Slicer 3D {dto.Mode} ({res.SliceCount} peças)");
            return Results.Ok(new { ok = true, res.SliceCount, res.TriangleCount, res.ModelWidthMm, res.ModelDepthMm, res.ModelHeightMm, res.SliceLabels, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/nest", (NestRequest req, WorkspaceStateService ws) =>
        {
            if (req.SheetWidthMm <= 0) req.SheetWidthMm = ws.Settings.Machine.BedWidthMm;
            if (req.SheetHeightMm <= 0) req.SheetHeightMm = ws.Settings.Machine.BedHeightMm;
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var res = TrueShapeNester.Nest(req);
            ws.LoadGeneratedGCode(res.SelectedSheetGCode, $"Nesting ({res.Placements.Count} peças, {res.UtilizationPercent:0.1}%)");
            return Results.Ok(new { ok = true, res.SheetCount, res.UtilizationPercent, res.TotalPartsAreaMm2, placed = res.Placements.Count, snapshot = ws.GetSnapshotInfo() });
        });

        // ==================== WAVE 4: VISION & AI SUPERPOWERS ====================
        app.MapPost("/api/cam/pass-through/split", (PassThroughDto dto, WorkspaceStateService ws) =>
        {
            double bedH = dto.UsableBedHeightMm ?? ws.Settings.Machine.BedHeightMm;
            var res = PassThroughSplitter.Split(ws.Document, bedH, dto.MarginMm, dto.RegistrationPowerPct, ws.Settings.Machine.MaxPwm);
            return Results.Ok(new { ok = true, res });
        });

        app.MapPost("/api/camera/scrap-detect", (ScrapDetectDto dto, CameraStateService cam, AppSettings settings) =>
        {
            var img = cam.GetBestBedViewJpeg();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Nenhum frame de câmera disponível." });
            var regions = ScrapDetector.DetectScrapRegions(img, settings.Machine.BedWidthMm, settings.Machine.BedHeightMm, dto.BrightnessThreshold, dto.InvertMaterialDark, dto.MinAreaMm2);
            return Results.Ok(new { ok = true, count = regions.Count, regions });
        });

        app.MapPost("/api/camera/scrap-place", (ScrapPlaceDto dto, CameraStateService cam, WorkspaceStateService ws, AppSettings settings) =>
        {
            var img = cam.GetBestBedViewJpeg();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Nenhum frame de câmera disponível." });
            var b = ws.Document.DrawingBounds;
            if (!b.IsValid) return Results.BadRequest(new { ok = false, error = "Carregue uma peça na mesa antes de posicionar em retalhos." });

            var regions = ScrapDetector.DetectScrapRegions(img, settings.Machine.BedWidthMm, settings.Machine.BedHeightMm, dto.BrightnessThreshold, dto.InvertMaterialDark);
            var hit = ScrapDetector.FindBestPlacement(regions, b.Width, b.Height, dto.MarginMm, dto.AllowRotate90);
            if (hit.Found)
            {
                if (hit.Rotated90) ws.PositionOrTransformJob(null, null, false, false, null, null, 90, null);
                ws.PositionOrTransformJob(hit.PlaceXMm, hit.PlaceYMm, false, false, null, null, null, null);
            }
            return Results.Ok(new { ok = hit.Found, placement = hit, regionsCount = regions.Count, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/camera/print-cut/align", (PrintCutAlignDto dto, CameraStateService cam, WorkspaceStateService ws, AppSettings settings) =>
        {
            var design = dto.DesignMarks.Select(p => (p.X, p.Y)).ToList();
            List<(double X, double Y)> observed;
            if (dto.ObservedMarks is { Count: >= 2 })
            {
                observed = dto.ObservedMarks.Select(p => (p.X, p.Y)).ToList();
            }
            else if (dto.AutoDetectFromCamera)
            {
                var img = cam.GetBestBedViewJpeg();
                if (img == null) return Results.BadRequest(new { ok = false, error = "Câmera sem imagem para detectar marcas fiduciais." });
                observed = PrintAndCutAligner.DetectFiducialCrosses(img, settings.Machine.BedWidthMm, settings.Machine.BedHeightMm, design);
            }
            else
            {
                return Results.BadRequest(new { ok = false, error = "Forneça as marcas observadas ou habilite detecção pela câmera." });
            }

            var tx = PrintAndCutAligner.SolveTransform(design, observed);
            if (dto.ApplyToWorkspace && !ws.Document.IsEmpty)
            {
                var aligned = PrintAndCutAligner.TransformGCode(ws.Document.ExportGCodeText(), tx);
                ws.LoadGeneratedGCode(aligned, $"{ws.Document.JobName} (Print&Cut)");
            }
            return Results.Ok(new { ok = true, transform = tx, observedMarks = observed, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapGet("/api/camera/sentinel/status", (AppSettings settings, VisualSafetySentinel sentinel) => Results.Ok(new
        {
            settings = settings.VisualSentinel,
            isMonitoring = sentinel.IsMonitoring,
            lastReport = sentinel.LastReport,
            lastAlert = sentinel.LastAlert
        }));

        app.MapPost("/api/camera/sentinel/config", (VisualSentinelSettings cfg, AppSettings settings) =>
        {
            cfg.ValidateAndClamp();
            settings.VisualSentinel = cfg;
            settings.Save();
            return Results.Ok(new { ok = true, settings = settings.VisualSentinel });
        });

        app.MapPost("/api/ai/vision-calibrate-test", async (VisionCalibrationRequest req, CameraStateService cam, VisionAutoCalibrator calibrator, CancellationToken ct) =>
        {
            var img = cam.GetBestBedViewJpeg();
            if (img == null) return Results.BadRequest(new { ok = false, error = "Nenhuma foto da câmera disponível." });
            var res = await calibrator.CalibrateFromImageAsync(img, req, ct);
            return res.Success ? Results.Ok(res) : Results.BadRequest(res);
        });

        // ==================== WAVE 5: MAINTENANCE HOUR METER ====================
        app.MapGet("/api/maintenance/status", (LaserHourMeterService meter) => Results.Ok(meter.GetStatus()));

        app.MapPost("/api/maintenance/reset/{taskId}", (string taskId, MaintenanceResetDto dto, LaserHourMeterService meter) =>
        {
            bool ok = meter.ResetTask(taskId, dto.Note);
            return ok ? Results.Ok(new { ok = true, status = meter.GetStatus() }) : Results.NotFound(new { ok = false, error = "Tarefa de manutenção não encontrada." });
        });
    }
}
