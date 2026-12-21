using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

internal static class CamRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/cam/fonts", () => Results.Ok(new { fonts = TrueTypeFontEngine.ListInstalledFonts() }));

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

        app.MapGet("/api/cam/cutaround/inner-candidates", (WorkspaceStateService ws) =>
        {
            var raw = CutAroundGenerator.DetectInnerCutoutCandidates(ws.Document);
            var list = raw.Select((poly, idx) =>
            {
                double minX = poly.Min(p => p.X), maxX = poly.Max(p => p.X);
                double minY = poly.Min(p => p.Y), maxY = poly.Max(p => p.Y);
                double area = 0;
                for (int i = 0; i < poly.Count; i++)
                {
                    var a = poly[i];
                    var b = poly[(i + 1) % poly.Count];
                    area += a.X * b.Y - b.X * a.Y;
                }
                return new
                {
                    index = idx,
                    points = poly.Select(p => new { x = Math.Round(p.X, 3), y = Math.Round(p.Y, 3) }),
                    widthMm = Math.Round(maxX - minX, 2),
                    heightMm = Math.Round(maxY - minY, 2),
                    areaMm2 = Math.Round(Math.Abs(area) * 0.5, 2),
                    centerX = Math.Round((minX + maxX) * 0.5, 3),
                    centerY = Math.Round((minY + maxY) * 0.5, 3)
                };
            }).ToList();
            return Results.Ok(new { ok = true, candidates = list });
        });

        app.MapPost("/api/cam/cutaround/inner-cut", (ApiRoutes.AddInnerCutDto dto, WorkspaceStateService ws) =>
        {
            var bounds = ws.Document.EngravingBounds.IsValid ? ws.Document.EngravingBounds : ws.Document.DrawingBounds;
            if (!bounds.IsValid || bounds.Width < 0.2 || bounds.Height < 0.2)
                return Results.BadRequest(new { ok = false, error = "Carregue um trabalho na mesa antes de marcar cortes internos." });

            var cfg = ws.Document.CutAroundConfig.Clone();
            if (!cfg.Enabled)
            {
                cfg.Enabled = true;
                cfg.Shape = CutAroundShape.Contour;
                cfg.MarginMm = 0.0;
                cfg.SpeedMmMin = 150;
                cfg.PowerPercent = 98;
                cfg.Passes = 1;
                cfg.LaserMode = "M3";
                cfg.AirAssist = true;
                cfg.IncludeInnerCuts = false;
            }

            if (dto.Points is { Count: >= 3 })
            {
                double pMinX = dto.Points.Min(p => p.X), pMaxX = dto.Points.Max(p => p.X);
                double pMinY = dto.Points.Min(p => p.Y), pMaxY = dto.Points.Max(p => p.Y);
                var normPts = new List<double>(dto.Points.Count * 2);
                foreach (var p in dto.Points)
                {
                    normPts.Add((p.X - bounds.MinX) / bounds.Width);
                    normPts.Add((p.Y - bounds.MinY) / bounds.Height);
                }
                cfg.ManualInnerCuts.Add(new ManualInnerCut
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Shape = InnerCutShape.Polygon,
                    NormX = ((pMinX + pMaxX) * 0.5 - bounds.MinX) / bounds.Width,
                    NormY = ((pMinY + pMaxY) * 0.5 - bounds.MinY) / bounds.Height,
                    NormWidth = Math.Max(0.003, (pMaxX - pMinX) / bounds.Width),
                    NormHeight = Math.Max(0.003, (pMaxY - pMinY) / bounds.Height),
                    NormPoints = normPts
                });
            }
            else
            {
                double x0 = Math.Min(dto.MinX, dto.MaxX);
                double x1 = Math.Max(dto.MinX, dto.MaxX);
                double y0 = Math.Min(dto.MinY, dto.MaxY);
                double y1 = Math.Max(dto.MinY, dto.MaxY);
                if (x1 - x0 < 0.3 || y1 - y0 < 0.3)
                    return Results.BadRequest(new { ok = false, error = "Área desenhada muito pequena." });

                cfg.ManualInnerCuts.Add(new ManualInnerCut
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Shape = dto.Shape,
                    NormX = ((x0 + x1) * 0.5 - bounds.MinX) / bounds.Width,
                    NormY = ((y0 + y1) * 0.5 - bounds.MinY) / bounds.Height,
                    NormWidth = (x1 - x0) / bounds.Width,
                    NormHeight = (y1 - y0) / bounds.Height,
                    CornerRadiusMm = dto.CornerRadiusMm
                });
            }

            ws.ApplyCutAround(cfg);
            return Results.Ok(new { ok = true, innerCutoutCount = ws.Document.CutAroundInnerCount, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/cutaround/inner-cut/toggle-at", (ApiRoutes.ToggleInnerCutAtDto dto, WorkspaceStateService ws) =>
        {
            var bounds = ws.Document.EngravingBounds.IsValid ? ws.Document.EngravingBounds : ws.Document.DrawingBounds;
            if (!bounds.IsValid)
                return Results.Ok(new { ok = true, action = "none", snapshot = ws.GetSnapshotInfo() });

            var cfg = ws.Document.CutAroundConfig.Clone();
            int removeIdx = -1;
            for (int i = cfg.ManualInnerCuts.Count - 1; i >= 0; i--)
            {
                var c = cfg.ManualInnerCuts[i];
                double halfW = Math.Max(0.25, c.NormWidth * bounds.Width * 0.5);
                double halfH = Math.Max(0.25, c.NormHeight * bounds.Height * 0.5);
                double cx = bounds.MinX + c.NormX * bounds.Width;
                double cy = bounds.MinY + c.NormY * bounds.Height;
                if (dto.X >= cx - halfW - 0.5 && dto.X <= cx + halfW + 0.5 &&
                    dto.Y >= cy - halfH - 0.5 && dto.Y <= cy + halfH + 0.5)
                {
                    removeIdx = i;
                    break;
                }
            }

            if (removeIdx >= 0)
            {
                cfg.ManualInnerCuts.RemoveAt(removeIdx);
                if (ws.Document.HasCutAround)
                    ws.ApplyCutAround(cfg);
                return Results.Ok(new { ok = true, action = "removed", snapshot = ws.GetSnapshotInfo() });
            }

            return Results.Ok(new { ok = true, action = "none", snapshot = ws.GetSnapshotInfo() });
        });

        app.MapDelete("/api/cam/cutaround/inner-cut/{id}", (string id, WorkspaceStateService ws) =>
        {
            var cfg = ws.Document.CutAroundConfig.Clone();
            cfg.ManualInnerCuts.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            if (ws.Document.HasCutAround)
                ws.ApplyCutAround(cfg);
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapDelete("/api/cam/cutaround/inner-cuts", (WorkspaceStateService ws) =>
        {
            var cfg = ws.Document.CutAroundConfig.Clone();
            cfg.ManualInnerCuts.Clear();
            if (ws.Document.HasCutAround)
                ws.ApplyCutAround(cfg);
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

        app.MapGet("/api/jigs", (JigLibraryService lib, WorkspaceStateService ws) =>
        {
            var active = ws.ActiveJig;
            return Results.Ok(new
            {
                jigs = lib.GetAll(),
                activeJig = active,
                activeSlots = active != null ? KeychainJigGenerator.ComputeSlots(active) : new List<JigSlotInfo>()
            });
        });

        app.MapPost("/api/jigs", (ApiRoutes.SaveJigDto dto, JigLibraryService lib, WorkspaceStateService ws) =>
        {
            var saved = lib.Upsert(dto.Jig);
            if (dto.SetActive) ws.SetActiveJig(saved);
            return Results.Ok(new { ok = true, jig = saved, slots = KeychainJigGenerator.ComputeSlots(saved) });
        });

        app.MapDelete("/api/jigs/{id}", (string id, JigLibraryService lib, WorkspaceStateService ws) =>
        {
            var deleted = lib.Delete(id);
            if (deleted && string.Equals(ws.ActiveJig?.Id, id, StringComparison.OrdinalIgnoreCase))
                ws.SetActiveJig(null);
            return Results.Ok(new { ok = true, deleted });
        });

        app.MapPost("/api/cam/jig/cut", (ApiRoutes.JigCutDto dto, JigLibraryService lib, WorkspaceStateService ws) =>
        {
            var preset = dto.Jig.Clone();
            preset.ValidateAndClamp();
            if (dto.SavePreset) preset = lib.Upsert(preset);
            ws.SetActiveJig(preset);
            var cmds = KeychainJigGenerator.GenerateJigCutCommands(preset, ws.Settings.Machine.MaxPwm);
            ws.LoadGeneratedCommands(cmds, $"Gabarito: {preset.Name}");
            return Results.Ok(new { ok = true, jig = preset, slots = KeychainJigGenerator.ComputeSlots(preset), snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/jig/parse-csv", (ApiRoutes.ParseJigCsvDto dto) =>
        {
            var result = KeychainJigGenerator.ParseBatchCsv(dto.CsvText ?? string.Empty, Math.Clamp(dto.MaxSlots, 1, 900));
            return Results.Ok(new { ok = true, result });
        });

        app.MapPost("/api/cam/jig/engrave-batch", (JigBatchEngraveRequest req, JigLibraryService lib, WorkspaceStateService ws) =>
        {
            JigPreset? jig = req.Jig;
            if (jig == null && !string.IsNullOrWhiteSpace(req.JigId)) jig = lib.GetByIdOrName(req.JigId);
            jig ??= ws.ActiveJig ?? lib.GetAll().FirstOrDefault();
            if (jig == null) return Results.BadRequest(new { ok = false, error = "Crie ou selecione um gabarito antes de gravar o lote." });

            ws.SetActiveJig(jig);
            try
            {
                var cmds = KeychainJigGenerator.GenerateBatchEngraveCommands(jig, req, ws.GetActiveImageBytes(), ws.Settings.Machine.MaxPwm);
                ws.LoadGeneratedCommands(cmds, $"Lote ({req.SourceMode}): {jig.Name}");
                var count = req.EnabledSlots is { Count: > 0 } ? req.EnabledSlots.Count : jig.GridCols * jig.GridRows;
                return Results.Ok(new { ok = true, slotCount = count, jig, snapshot = ws.GetSnapshotInfo() });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
        });

        app.MapPost("/api/cam/material-test", (MaterialTestRequest req, WorkspaceStateService ws) =>
        {
            req.MaxPwm = ws.Settings.Machine.MaxPwm;
            var gcode = MaterialTestGenerator.GenerateTestGridGCode(req);
            ws.LoadGeneratedGCode(gcode, $"Teste {req.Title}");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/cam/cutting-test", (ApiRoutes.CuttingTestDto dto, WorkspaceStateService ws) =>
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

        app.MapPost("/api/cam/ramp-test", (ApiRoutes.RampTestDto dto, WorkspaceStateService ws) =>
        {
            var gcode = MaterialTestGenerator.GenerateRampTestGCode(dto.LengthMm, dto.LineCount, dto.SpacingMm, dto.SpeedMmMin, dto.PowerPct, ws.Settings.Machine.MaxPwm);
            ws.LoadGeneratedGCode(gcode, "Teste de Rampa de Foco");
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });
    }
}
