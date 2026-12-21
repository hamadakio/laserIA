using System.Text;
using System.Text.Json;
using LaserIA.AI.Agent;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Projects;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

internal static class WorkspaceRoutes
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/workspace/state", (WorkspaceStateService ws) =>
        {
            var snap = ws.GetSnapshotInfo();
            var segs = ws.Document.Segments;
            var cutSegs = new List<RenderSegment>();
            var engraveSegs = new List<RenderSegment>();
            var travelSegs = new List<RenderSegment>();
            for (int i = 0; i < segs.Count; i++)
            {
                var s = segs[i];
                if (s.Kind == SegmentKind.Cut) cutSegs.Add(s);
                else if (s.Kind == SegmentKind.Engrave) engraveSegs.Add(s);
                else travelSegs.Add(s);
            }

            static object MapSeg(RenderSegment s) => new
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
            };

            const int maxEngrave = 90000;
            const int maxTravel = 12000;
            var renderSegs = new List<object>(cutSegs.Count + Math.Min(engraveSegs.Count, maxEngrave) + Math.Min(travelSegs.Count, maxTravel));

            if (travelSegs.Count <= maxTravel)
                foreach (var s in travelSegs) renderSegs.Add(MapSeg(s));
            else
            {
                double stride = travelSegs.Count / (double)maxTravel;
                for (int i = 0; i < maxTravel; i++) renderSegs.Add(MapSeg(travelSegs[(int)(i * stride)]));
            }

            if (engraveSegs.Count <= maxEngrave)
                foreach (var s in engraveSegs) renderSegs.Add(MapSeg(s));
            else
            {
                double stride = engraveSegs.Count / (double)maxEngrave;
                for (int i = 0; i < maxEngrave; i++) renderSegs.Add(MapSeg(engraveSegs[(int)(i * stride)]));
            }

            foreach (var s in cutSegs) renderSegs.Add(MapSeg(s));

            return Results.Ok(new
            {
                snapshot = snap,
                bedWidthMm = ws.Settings.Machine.BedWidthMm,
                bedHeightMm = ws.Settings.Machine.BedHeightMm,
                cutAroundPolygon = ws.Document.CutAroundPolygon.Select(p => new { x = p.X, y = p.Y }),
                cutAroundPolygons = ws.Document.CutAroundPolygons.Select(poly => poly.Select(p => new { x = p.X, y = p.Y })),
                cutAroundInnerCount = ws.Document.CutAroundInnerCount,
                activeJig = ws.ActiveJig,
                activeJigSlots = ws.ActiveJig != null ? KeychainJigGenerator.ComputeSlots(ws.ActiveJig) : new List<JigSlotInfo>(),
                costEstimate = JobCostCalculator.Calculate(ws.Document, ws.Settings.Machine),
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

            if (ext == ".laseria")
            {
                var pkg = JsonSerializer.Deserialize<LaserProjectPackage>(Encoding.UTF8.GetString(bytes), JsonOpts);
                if (pkg == null) return Results.BadRequest(new { error = "Arquivo .laseria inválido." });
                ws.ImportProjectPackage(pkg);
            }
            else if (ext is ".nc" or ".gcode" or ".gc" or ".tap" or ".txt")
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

        app.MapGet("/api/workspace/project/export", (WorkspaceStateService ws) =>
        {
            var pkg = ws.ExportProjectPackage();
            var json = JsonSerializer.Serialize(pkg, JsonOpts);
            var baseName = string.IsNullOrWhiteSpace(pkg.JobName) ? "projeto" : Path.GetFileNameWithoutExtension(pkg.JobName);
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "projeto";
            return Results.File(Encoding.UTF8.GetBytes(json), "application/json", $"{baseName}.laseria");
        });

        app.MapPost("/api/workspace/project/import", async (HttpRequest req, WorkspaceStateService ws, LaserAiAgent agent) =>
        {
            LaserProjectPackage? pkg = null;
            if (req.HasFormContentType)
            {
                var form = await req.ReadFormAsync();
                var file = form.Files.FirstOrDefault();
                if (file == null || file.Length == 0) return Results.BadRequest(new { ok = false, error = "Arquivo vazio." });
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                pkg = JsonSerializer.Deserialize<LaserProjectPackage>(Encoding.UTF8.GetString(ms.ToArray()), JsonOpts);
            }
            else
            {
                pkg = await JsonSerializer.DeserializeAsync<LaserProjectPackage>(req.Body, JsonOpts);
            }

            if (pkg == null) return Results.BadRequest(new { ok = false, error = "Projeto .laseria inválido." });
            ws.ImportProjectPackage(pkg);
            agent.NotifyNewFileLoaded(pkg.JobName);
            return Results.Ok(new { ok = true, jobName = pkg.JobName, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapGet("/api/workspace/image-preview", (WorkspaceStateService ws) =>
        {
            var png = ws.GetActiveImagePreviewPng();
            return png == null ? Results.NotFound() : Results.File(png, "image/png");
        });

        app.MapGet("/api/workspace/export-gcode", (WorkspaceStateService ws) =>
        {
            var text = ws.Document.ExportGCodeText(
                ws.Settings.Machine.ReturnToOriginOnJobComplete,
                ws.Settings.Machine.ReturnOriginXMm,
                ws.Settings.Machine.ReturnOriginYMm);
            var name = string.IsNullOrWhiteSpace(ws.Document.JobName) ? "laseria_job.nc" : Path.ChangeExtension(ws.Document.JobName, ".nc");
            return Results.File(Encoding.UTF8.GetBytes(text), "text/plain", name);
        });

        app.MapPost("/api/workspace/transform", async (ApiRoutes.TransformRequestDto dto, WorkspaceStateService ws) =>
        {
            if (ws.Machine.IsFraming)
                await ws.Machine.CancelFramingAsync();
            ws.PositionOrTransformJob(dto.MoveToX, dto.MoveToY, dto.CenterOnBed, dto.ResetToOrigin, dto.TranslateDx, dto.TranslateDy, dto.RotateDeg, dto.ScaleFactor, dto.TargetWidthMm, dto.TargetHeightMm, dto.KeepAspectRatio);
            return Results.Ok(new { ok = true, snapshot = ws.GetSnapshotInfo() });
        });

        app.MapPost("/api/workspace/clear", (WorkspaceStateService ws, LaserAiAgent agent) =>
        {
            ws.ClearWorkspace();
            agent.NotifyNewFileLoaded(null);
            return Results.Ok(new { ok = true });
        });
    }
}
