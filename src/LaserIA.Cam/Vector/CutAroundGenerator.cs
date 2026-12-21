using System.Globalization;
using Clipper2Lib;
using LaserIA.Core.GCode;

namespace LaserIA.Cam.Vector;

public static class CutAroundGenerator
{
    private const double Scale = 1000.0;

    public static void ApplyToDocument(GCodeDocument doc, CutAroundConfig config, int maxPwm = 1000)
    {
        var bounds = doc.EngravingBounds.IsValid ? doc.EngravingBounds : doc.DrawingBounds;
        if (!bounds.IsValid)
            throw new InvalidOperationException("Não há geometria de gravação válida para aplicar o corte em volta.");

        config.ValidateAndClamp();
        var (innerRaw, outerRaw) = BuildCategorizedPolygons(doc, bounds, config);
        if (config.KerfMm > 0.001)
        {
            double halfKerf = config.KerfMm * 0.5;
            outerRaw = VectorPathOptimizer.ApplyKerfOffset(outerRaw, halfKerf);
            innerRaw = VectorPathOptimizer.ApplyKerfOffset(innerRaw, -halfKerf);
        }
        var innerOrdered = OrderPolygonsNearestNeighbor(innerRaw, bounds.MinX, bounds.MinY);
        double outerStartX = innerOrdered.Count > 0 ? innerOrdered[^1][0].X : bounds.MinX;
        double outerStartY = innerOrdered.Count > 0 ? innerOrdered[^1][0].Y : bounds.MinY;
        var outerOrdered = OrderPolygonsNearestNeighbor(outerRaw, outerStartX, outerStartY);
        var polygons = innerOrdered.Concat(outerOrdered).ToList();

        var commands = new List<GCodeCommand>();
        void Add(string line)
        {
            var c = GCodeParser.ParseLine(line, "CUT", "#F97316", GCodeStepKind.CutAround);
            if (c != null) commands.Add(c);
        }

        int sVal = (int)Math.Round((config.PowerPercent / 100.0) * Math.Max(1, maxPwm));
        string kerfTag = config.KerfMm > 0.001 ? $" | Kerf {config.KerfMm:0.##}mm" : string.Empty;
        string tabsTag = config.TabCount > 0 ? $" | {config.TabCount} tabs ({config.TabWidthMm:0.#}mm)" : string.Empty;
        Add(innerOrdered.Count > 0
            ? $"; === CutAround (Corte em Volta — {innerOrdered.Count} corte(s) interno(s) + {outerOrdered.Count} peça(s) externa(s){kerfTag}{tabsTag}) ==="
            : $"; === CutAround (Corte em Volta — {outerOrdered.Count} peça(s){kerfTag}{tabsTag}) ===");
        Add("G90");
        Add("G21");
        Add("M5 S0");
        if (Math.Abs(config.ZOffsetMm) > 0.001)
            Add($"G0 Z{config.ZOffsetMm.ToString("0.###", CultureInfo.InvariantCulture)}");
        bool airUsed = config.AirAssistLevel != LaserIA.Core.Layers.AirAssistLevel.Off;
        if (config.AirAssistLevel == LaserIA.Core.Layers.AirAssistLevel.LowM7) Add("M7");
        else if (config.AirAssistLevel == LaserIA.Core.Layers.AirAssistLevel.HighM8) Add("M8");
        Add($"F{config.SpeedMmMin}");

        for (int polyIdx = 0; polyIdx < polygons.Count; polyIdx++)
        {
            var poly = polygons[polyIdx];
            if (poly.Count < 3) continue;

            bool isInner = polyIdx < innerOrdered.Count;
            if (isInner)
                Add($"; --- Corte Interno {polyIdx + 1}/{innerOrdered.Count} ---");
            else if (outerOrdered.Count > 1 || innerOrdered.Count > 0)
                Add($"; --- Peça Externa {polyIdx - innerOrdered.Count + 1}/{outerOrdered.Count} ---");

            var procOpts = new VectorPathOptimizer.CutProcessOptions(
                TabCount: config.TabCount,
                TabWidthMm: config.TabWidthMm,
                LeadInMm: config.LeadInMm,
                LeadOutMm: config.LeadOutMm,
                OvercutMm: config.OvercutMm,
                PerforationCutMm: config.PerforationCutMm,
                PerforationGapMm: config.PerforationGapMm,
                IsInnerContour: isInner);

            double curZ = config.ZOffsetMm;
            for (int pass = 1; pass <= config.Passes; pass++)
            {
                if (pass > 1 && config.ZStepMm > 0)
                {
                    curZ -= config.ZStepMm;
                    if (config.ManualFocusZStep)
                        Add($"; @MANUAL_Z_STEP delta=-{config.ZStepMm.ToString("0.###", CultureInfo.InvariantCulture)} pass={pass}/{config.Passes}");
                    else
                        Add($"G0 Z{curZ.ToString("0.###", CultureInfo.InvariantCulture)}");
                }

                VectorPathOptimizer.EmitClosedLoopAdvanced(Add, poly, sVal, config.LaserMode, procOpts);
            }

            if (config.ZStepMm > 0 && !config.ManualFocusZStep && Math.Abs(curZ - config.ZOffsetMm) > 0.001 && polyIdx < polygons.Count - 1)
                Add($"G0 Z{config.ZOffsetMm.ToString("0.###", CultureInfo.InvariantCulture)}");
        }

        if (Math.Abs(config.ZOffsetMm) > 0.001) Add("G0 Z0");
        if (airUsed) Add("M9");
        doc.SetCutAround(config, commands, polygons.Select(p => (IReadOnlyList<(double X, double Y)>)p).ToList(), maxPwm, innerOrdered.Count);
    }

    public static List<(double X, double Y)> BuildPolygon(GCodeDocument doc, BoundingBox bounds, CutAroundConfig cfg)
    {
        var polys = BuildPolygons(doc, bounds, cfg);
        return polys.Count > 0 ? polys[0] : new List<(double X, double Y)>();
    }

    public static List<List<(double X, double Y)>> BuildPolygons(GCodeDocument doc, BoundingBox bounds, CutAroundConfig cfg)
    {
        var (inner, outer) = BuildCategorizedPolygons(doc, bounds, cfg);
        return inner.Concat(outer).ToList();
    }

    public static (List<List<(double X, double Y)>> InnerCutouts, List<List<(double X, double Y)>> OuterContours) BuildCategorizedPolygons(
        GCodeDocument doc, BoundingBox bounds, CutAroundConfig cfg)
    {
        double m = cfg.MarginMm;
        double minX = bounds.MinX - m;
        double maxX = bounds.MaxX + m;
        double minY = bounds.MinY - m;
        double maxY = bounds.MaxY + m;
        double cx = bounds.CenterX;
        double cy = bounds.CenterY;
        double w = maxX - minX;
        double h = maxY - minY;

        var manualInners = BuildManualInnerCutPolygons(bounds, cfg);
        switch (cfg.Shape)
        {
            case CutAroundShape.RoundedRectangle:
                return (manualInners, new() { BuildRoundedRect(minX, minY, w, h, Math.Min(cfg.CornerRadiusMm, Math.Min(w, h) * 0.48)) });

            case CutAroundShape.Circle:
            {
                var pts = doc.GetEngravingBurningPointsSample(12000);
                if (pts.Count >= 2)
                {
                    var (mecCx, mecCy, mecR) = ComputeMinimumEnclosingCircle(pts);
                    double r = Math.Max(0.1, mecR + m);
                    return (manualInners, new() { BuildEllipse(mecCx, mecCy, r, r, 72) });
                }
                double fallbackR = Math.Max(bounds.Width, bounds.Height) * 0.5 + m;
                return (manualInners, new() { BuildEllipse(cx, cy, fallbackR, fallbackR, 72) });
            }

            case CutAroundShape.Ellipse:
            {
                double rx0 = Math.Max(0.1, bounds.Width * 0.5);
                double ry0 = Math.Max(0.1, bounds.Height * 0.5);
                var pts = doc.GetEngravingBurningPointsSample(12000);
                double maxNorm = 1.0;
                foreach (var p in pts)
                {
                    double nx = (p.X - cx) / rx0;
                    double ny = (p.Y - cy) / ry0;
                    double norm = Math.Sqrt(nx * nx + ny * ny);
                    if (norm > maxNorm) maxNorm = norm;
                }
                return (manualInners, new() { BuildEllipse(cx, cy, rx0 * maxNorm + m, ry0 * maxNorm + m, 72) });
            }

            case CutAroundShape.Contour:
            {
                var (autoInners, outers) = BuildClipperContoursCategorized(doc, minX, minY, maxX, maxY, cfg);
                if (manualInners.Count == 0)
                    return (autoInners, outers);

                // Merge manual + auto inner cutouts, deduplicating any auto cutout whose centroid falls inside a manual cut box
                var merged = new List<List<(double X, double Y)>>(manualInners);
                var manualBoxes = manualInners.Select(p => (
                    MinX: p.Min(pt => pt.X), MaxX: p.Max(pt => pt.X),
                    MinY: p.Min(pt => pt.Y), MaxY: p.Max(pt => pt.Y))).ToList();
                foreach (var autoPoly in autoInners)
                {
                    double acx = autoPoly.Average(pt => pt.X);
                    double acy = autoPoly.Average(pt => pt.Y);
                    bool covered = manualBoxes.Any(b => acx >= b.MinX && acx <= b.MaxX && acy >= b.MinY && acy <= b.MaxY);
                    if (!covered) merged.Add(autoPoly);
                }
                return (merged, outers);
            }

            default:
                return (manualInners, new() { new List<(double, double)> { (minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY) } });
        }
    }

    public static List<List<(double X, double Y)>> DetectInnerCutoutCandidates(GCodeDocument doc, double minAreaMm2 = 0.0)
    {
        var bounds = doc.EngravingBounds.IsValid ? doc.EngravingBounds : doc.DrawingBounds;
        if (!bounds.IsValid) return new();

        var probeCfg = new CutAroundConfig
        {
            Enabled = true,
            Shape = CutAroundShape.Contour,
            MarginMm = 0.0,
            IncludeInnerCuts = true,
            MinInnerCutAreaMm2 = minAreaMm2,
            SeparateParts = true
        };
        probeCfg.ValidateAndClamp();
        var (inners, _) = BuildClipperContoursCategorized(doc, bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY, probeCfg);
        return inners;
    }

    private static List<List<(double X, double Y)>> BuildManualInnerCutPolygons(BoundingBox bounds, CutAroundConfig cfg)
    {
        var result = new List<List<(double X, double Y)>>();
        if (!bounds.IsValid || cfg.ManualInnerCuts == null || cfg.ManualInnerCuts.Count == 0)
            return result;

        foreach (var item in cfg.ManualInnerCuts)
        {
            if (item.Shape == InnerCutShape.Polygon && item.NormPoints is { Count: >= 6 })
            {
                var pts = new List<(double X, double Y)>(item.NormPoints.Count / 2);
                for (int i = 0; i + 1 < item.NormPoints.Count; i += 2)
                {
                    pts.Add((
                        bounds.MinX + item.NormPoints[i] * bounds.Width,
                        bounds.MinY + item.NormPoints[i + 1] * bounds.Height));
                }
                if (pts.Count >= 3)
                {
                    result.Add(pts);
                    continue;
                }
            }

            double w = Math.Max(0.3, item.NormWidth * bounds.Width);
            double h = Math.Max(0.3, item.NormHeight * bounds.Height);
            double cx = bounds.MinX + item.NormX * bounds.Width;
            double cy = bounds.MinY + item.NormY * bounds.Height;
            if (item.Shape == InnerCutShape.Circle)
            {
                result.Add(BuildEllipse(cx, cy, w * 0.5, h * 0.5, 48));
            }
            else if (item.Shape == InnerCutShape.RoundedRectangle && item.CornerRadiusMm > 0.05)
            {
                result.Add(BuildRoundedRect(cx - w * 0.5, cy - h * 0.5, w, h, Math.Min(item.CornerRadiusMm, Math.Min(w, h) * 0.48)));
            }
            else
            {
                result.Add(new List<(double, double)>
                {
                    (cx - w * 0.5, cy - h * 0.5),
                    (cx + w * 0.5, cy - h * 0.5),
                    (cx + w * 0.5, cy + h * 0.5),
                    (cx - w * 0.5, cy + h * 0.5)
                });
            }
        }
        return result;
    }

    private static List<List<(double X, double Y)>> OrderPolygonsNearestNeighbor(List<List<(double X, double Y)>> polys, double startX, double startY)
    {
        if (polys.Count <= 1) return polys;
        var remaining = polys.Where(p => p.Count >= 3).ToList();
        var ordered = new List<List<(double X, double Y)>>(remaining.Count);
        double curX = startX, curY = startY;

        while (remaining.Count > 0)
        {
            int bestIdx = 0;
            double bestDist2 = double.MaxValue;
            for (int i = 0; i < remaining.Count; i++)
            {
                var p0 = remaining[i][0];
                double dx = p0.X - curX, dy = p0.Y - curY;
                double d2 = dx * dx + dy * dy;
                if (d2 < bestDist2)
                {
                    bestDist2 = d2;
                    bestIdx = i;
                }
            }
            var chosen = remaining[bestIdx];
            remaining.RemoveAt(bestIdx);
            ordered.Add(chosen);
            curX = chosen[0].X;
            curY = chosen[0].Y;
        }
        return ordered;
    }

    public static (double Cx, double Cy, double Radius) ComputeMinimumEnclosingCircle(IReadOnlyList<(double X, double Y)> rawPoints)
    {
        var hull = rawPoints.Count > 3 ? FramingGenerator.ComputeConvexHull(rawPoints) : rawPoints.ToList();
        if (hull.Count == 0) return (0, 0, 0);
        if (hull.Count == 1) return (hull[0].X, hull[0].Y, 0);

        // Deterministic Welzl iterative O(n) on hull vertices
        var pts = hull.ToList();
        var circle = MakeCircle2(pts[0], pts[1]);

        for (int i = 2; i < pts.Count; i++)
        {
            if (IsInside(circle, pts[i])) continue;
            circle = (pts[i].X, pts[i].Y, 0.0);
            for (int j = 0; j < i; j++)
            {
                if (IsInside(circle, pts[j])) continue;
                circle = MakeCircle2(pts[i], pts[j]);
                for (int k = 0; k < j; k++)
                {
                    if (IsInside(circle, pts[k])) continue;
                    circle = MakeCircle3(pts[i], pts[j], pts[k]);
                }
            }
        }
        return circle;
    }

    private static bool IsInside((double Cx, double Cy, double R) c, (double X, double Y) p)
    {
        double dx = p.X - c.Cx, dy = p.Y - c.Cy;
        return dx * dx + dy * dy <= (c.R + 1e-6) * (c.R + 1e-6);
    }

    private static (double Cx, double Cy, double R) MakeCircle2((double X, double Y) a, (double X, double Y) b)
    {
        double cx = (a.X + b.X) * 0.5;
        double cy = (a.Y + b.Y) * 0.5;
        double r = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) * 0.5;
        return (cx, cy, r);
    }

    private static (double Cx, double Cy, double R) MakeCircle3((double X, double Y) a, (double X, double Y) b, (double X, double Y) c)
    {
        double ox = (Math.Min(Math.Min(a.X, b.X), c.X) + Math.Max(Math.Max(a.X, b.X), c.X)) * 0.5;
        double oy = (Math.Min(Math.Min(a.Y, b.Y), c.Y) + Math.Max(Math.Max(a.Y, b.Y), c.Y)) * 0.5;
        double ax = a.X - ox, ay = a.Y - oy;
        double bx = b.X - ox, by = b.Y - oy;
        double cx = c.X - ox, cy = c.Y - oy;
        double d = (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by)) * 2.0;
        if (Math.Abs(d) < 1e-12)
        {
            var c12 = MakeCircle2(a, b);
            var c23 = MakeCircle2(b, c);
            var c13 = MakeCircle2(a, c);
            return c12.R >= c23.R && c12.R >= c13.R ? c12 : (c23.R >= c13.R ? c23 : c13);
        }
        double a2 = ax * ax + ay * ay, b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
        double ux = ox + (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d;
        double uy = oy + (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d;
        double r = Math.Sqrt((a.X - ux) * (a.X - ux) + (a.Y - uy) * (a.Y - uy));
        return (ux, uy, r);
    }

    private static (List<List<(double X, double Y)>> InnerCutouts, List<List<(double X, double Y)>> OuterContours) BuildClipperContoursCategorized(
        GCodeDocument doc,
        double fallbackMinX, double fallbackMinY, double fallbackMaxX, double fallbackMaxY,
        CutAroundConfig cfg)
    {
        var fallbackRect = new List<(double X, double Y)>
        {
            (fallbackMinX, fallbackMinY),
            (fallbackMaxX, fallbackMinY),
            (fallbackMaxX, fallbackMaxY),
            (fallbackMinX, fallbackMaxY)
        };

        var segments = doc.Segments.Where(s => s.Kind == SegmentKind.Engrave).ToList();
        if (segments.Count == 0)
            segments = doc.Segments.Where(s => s.Kind == SegmentKind.Cut).ToList();
        if (segments.Count == 0)
            return (new(), new() { fallbackRect });

        var bounds = doc.EngravingBounds.IsValid ? doc.EngravingBounds : doc.DrawingBounds;
        double maxDim = bounds.IsValid ? Math.Max(bounds.Width, bounds.Height) : 0;
        if (maxDim < 0.1)
            return (new(), new() { fallbackRect });

        // 1. High-definition occupancy grid padded for morphological closing
        double cell = Math.Clamp(maxDim / 640.0, 0.07, 0.22);
        double baseCloseMm = Math.Clamp(maxDim * 0.006, 0.30, 0.65);
        double closeMm = cfg.PartMergeGapMm > 0.05 ? Math.Max(baseCloseMm, cfg.PartMergeGapMm * 0.5) : baseCloseMm;
        int padCells = (int)Math.Ceiling(closeMm / cell) + 6;
        int gridW = (int)Math.Ceiling(bounds.Width / cell) + 2 * padCells + 1;
        int gridH = (int)Math.Ceiling(bounds.Height / cell) + 2 * padCells + 1;
        double originX = bounds.MinX - padCells * cell;
        double originY = bounds.MinY - padCells * cell;

        var mask = new bool[gridW * gridH];
        foreach (var seg in segments)
        {
            double dx = seg.X2 - seg.X1;
            double dy = seg.Y2 - seg.Y1;
            double len = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Ceiling(len / (cell * 0.5)));
            for (int s = 0; s <= steps; s++)
            {
                double t = s / (double)steps;
                double px = seg.X1 + dx * t;
                double py = seg.Y1 + dy * t;
                int gx = Math.Clamp((int)Math.Floor((px - originX) / cell), 1, gridW - 2);
                int gy = Math.Clamp((int)Math.Floor((py - originY) / cell), 1, gridH - 2);
                mask[gy * gridW + gx] = true;
            }
        }

        // 2. Morphological closing via exact 2-pass EDT: dilate -> fill interior holes -> exact erode (preserving original strokes)
        float closeCells = (float)(closeMm / cell);
        float closeThresh2 = closeCells * closeCells;
        var dist2Mask = ComputeSquaredEdt(mask, gridW, gridH);
        var dilated = new bool[gridW * gridH];
        for (int i = 0; i < dilated.Length; i++)
            dilated[i] = dist2Mask[i] <= closeThresh2;

        var exterior = MarkExterior4Connected(dilated, gridW, gridH);
        var dist2Outside = ComputeSquaredEdt(exterior, gridW, gridH);
        float erodeCells = closeCells;
        float erodeThresh2 = erodeCells * erodeCells;

        var closed = new bool[gridW * gridH];
        for (int i = 0; i < closed.Length; i++)
            closed[i] = dist2Outside[i] >= erodeThresh2 || mask[i];

        var outerReachable = MarkExterior4Connected(closed, gridW, gridH);
        var finalMask = new bool[gridW * gridH];
        for (int i = 0; i < finalMask.Length; i++)
            finalMask[i] = !outerReachable[i];

        // 3. Extract 4-connected components and drop tiny dust specks
        var components = ExtractConnectedComponents(finalMask, gridW, gridH);
        if (components.Count == 0)
            return (new(), new() { fallbackRect });

        double cellAreaMm2 = cell * cell;
        double minNoiseAreaMm2 = Math.Max(0.20, maxDim * maxDim * 0.00004);
        var keptComponents = components.Where(c => c.Count * cellAreaMm2 >= minNoiseAreaMm2).ToList();
        if (keptComponents.Count == 0)
            keptComponents.Add(components.OrderByDescending(c => c.Count).First());

        var tracedContours = new List<List<(double X, double Y)>>();
        if (!cfg.SeparateParts)
        {
            // Keep only filtered components in mask, bridge into one continuous piece
            var unifiedMask = new bool[gridW * gridH];
            foreach (var comp in keptComponents)
                foreach (var idx in comp)
                    unifiedMask[idx] = true;

            int bridgeRadius = Math.Max(1, (int)Math.Ceiling(0.6 / cell));
            if (keptComponents.Count > 1 && BridgeDisconnectedComponents(unifiedMask, gridW, gridH, bridgeRadius))
            {
                var recheckOuter = MarkExterior4Connected(unifiedMask, gridW, gridH);
                for (int i = 0; i < unifiedMask.Length; i++)
                    unifiedMask[i] = !recheckOuter[i];
            }

            var single = TraceOuterBoundary(unifiedMask, gridW, gridH, originX, originY, cell);
            if (single.Count >= 3)
                tracedContours.Add(single);
        }
        else
        {
            // Trace each separated component on a tight local sub-grid
            foreach (var comp in keptComponents)
            {
                int minGx = int.MaxValue, maxGx = int.MinValue;
                int minGy = int.MaxValue, maxGy = int.MinValue;
                foreach (var idx in comp)
                {
                    int gx = idx % gridW;
                    int gy = idx / gridW;
                    if (gx < minGx) minGx = gx;
                    if (gx > maxGx) maxGx = gx;
                    if (gy < minGy) minGy = gy;
                    if (gy > maxGy) maxGy = gy;
                }

                const int localPad = 2;
                int subW = (maxGx - minGx + 1) + localPad * 2;
                int subH = (maxGy - minGy + 1) + localPad * 2;
                var subMask = new bool[subW * subH];
                foreach (var idx in comp)
                {
                    int lx = (idx % gridW) - minGx + localPad;
                    int ly = (idx / gridW) - minGy + localPad;
                    subMask[ly * subW + lx] = true;
                }

                double subOriginX = originX + (minGx - localPad) * cell;
                double subOriginY = originY + (minGy - localPad) * cell;
                var loop = TraceOuterBoundary(subMask, subW, subH, subOriginX, subOriginY, cell);
                if (loop.Count >= 3)
                    tracedContours.Add(loop);
            }
        }

        if (tracedContours.Count == 0)
        {
            var pts = doc.GetEngravingBurningPointsSample(12000);
            return (new(), new() { pts.Count >= 3 ? FramingGenerator.ComputeConvexHull(pts) : fallbackRect });
        }

        // 4. Smart inner cutout detection (slots, mortises, keyring holes) — exact 0 mm offset
        var innerCutouts = cfg.IncludeInnerCuts
            ? ExtractInnerCutouts(mask, keptComponents, gridW, gridH, originX, originY, cell, maxDim, cfg)
            : new List<List<(double X, double Y)>>();

        // 5. Shrink-free Taubin smoothing + fine RDP + selective Chaikin curve refinement
        double rdpEps = Math.Clamp(maxDim * 0.0016, 0.08, 0.18);
        var paths = new Paths64(tracedContours.Count);
        foreach (var raw in tracedContours)
        {
            var smoothed = SmoothClosedPolygonTaubin(raw, iterations: 4, lambda: 0.5, mu: -0.52);
            var simplified = SimplifyClosedPolygonRdp(smoothed, rdpEps);
            var refined = RefineCurvesChaikin(simplified, minTurnDeg: 15.0);
            if (refined.Count < 3) continue;
            paths.Add(new Path64(refined.Select(p => new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale)))));
        }

        if (paths.Count == 0)
            return (innerCutouts, new() { fallbackRect });

        // 6. Apply Clipper2 union/inflate across ALL component paths simultaneously
        double marginMm = cfg.MarginMm;
        Paths64 resultPaths;
        if (marginMm > 1e-4)
        {
            var offsetter = new ClipperOffset(miterLimit: 2.0, arcTolerance: Math.Max(0.03, maxDim * 0.0004) * Scale);
            offsetter.AddPaths(paths, JoinType.Round, EndType.Polygon);
            resultPaths = new Paths64();
            offsetter.Execute(marginMm * Scale, resultPaths);
        }
        else
        {
            resultPaths = Clipper.Union(paths, FillRule.NonZero);
        }

        if (resultPaths.Count == 0)
            return (innerCutouts, paths.Select(p => p.Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList()).ToList());

        // Keep outer shells only (Clipper2 positive area = outer shell, negative area = hole)
        var outerPaths = resultPaths.Where(p => Clipper.Area(p) > 0).ToList();
        if (outerPaths.Count == 0)
            outerPaths = resultPaths.ToList();

        double minPathAreaScaled = minNoiseAreaMm2 * Scale * Scale;
        var filteredPaths = outerPaths.Where(p => Math.Abs(Clipper.Area(p)) >= minPathAreaScaled).ToList();
        if (filteredPaths.Count == 0)
            filteredPaths.Add(outerPaths.OrderByDescending(p => Math.Abs(Clipper.Area(p))).First());

        double clipperSimpEps = Math.Max(0.04, maxDim * 0.0006) * Scale;
        var output = new List<List<(double X, double Y)>>(filteredPaths.Count);
        foreach (var path in filteredPaths)
        {
            var finalPath = Clipper.SimplifyPath(path, clipperSimpEps, true);
            if (finalPath.Count < 3) finalPath = path;
            if (finalPath.Count >= 3)
                output.Add(finalPath.Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList());
        }

        return (innerCutouts, output.Count > 0 ? output : new() { fallbackRect });
    }

    private static List<List<(double X, double Y)>> ExtractInnerCutouts(
        bool[] mask,
        List<List<int>> keptComponents,
        int gridW,
        int gridH,
        double originX,
        double originY,
        double cell,
        double maxDim,
        CutAroundConfig cfg)
    {
        var innerCutouts = new List<List<(double X, double Y)>>();
        int totalCells = gridW * gridH;
        double cellAreaMm2 = cell * cell;

        // Zero-shrinkage 1-cell bridge: seals 1-cell horizontal/vertical scanline gaps WITHOUT crushing narrow slot interiors
        var innerClosed = (bool[])mask.Clone();
        for (int gy = 1; gy < gridH - 1; gy++)
        {
            int row = gy * gridW;
            for (int gx = 1; gx < gridW - 1; gx++)
            {
                int idx = row + gx;
                if (innerClosed[idx]) continue;
                if ((mask[idx - 1] && mask[idx + 1]) || (mask[idx - gridW] && mask[idx + gridW]))
                    innerClosed[idx] = true;
            }
        }

        var innerOuter = MarkExterior4Connected(innerClosed, gridW, gridH);

        var compIdByCell = new int[totalCells];
        var compAreasMm2 = new double[keptComponents.Count + 1];
        for (int ci = 0; ci < keptComponents.Count; ci++)
        {
            int id = ci + 1;
            var comp = keptComponents[ci];
            compAreasMm2[id] = comp.Count * cellAreaMm2;
            foreach (var idx in comp)
                compIdByCell[idx] = id;
        }

        var interiorVoidMask = new bool[totalCells];
        for (int i = 0; i < totalCells; i++)
            interiorVoidMask[i] = compIdByCell[i] > 0 && !innerClosed[i] && !innerOuter[i];

        var holes = ExtractConnectedComponents(interiorVoidMask, gridW, gridH);
        double simpEpsMm = Math.Clamp(cell * 0.75, 0.06, 0.14);
        double clipperEpsScaled = Math.Max(0.03, cell * 0.35) * Scale;
        double minAreaMm2 = cfg.MinInnerCutAreaMm2 > 0.01
            ? cfg.MinInnerCutAreaMm2
            : Math.Clamp(maxDim * maxDim * 0.00025, 1.5, 6.0);
        double minInscribedDiamMm = Math.Clamp(maxDim * 0.0045, 0.35, 1.0);

        foreach (var hole in holes)
        {
            double areaMm2 = hole.Count * cellAreaMm2;
            if (areaMm2 < minAreaMm2) continue;

            int parentId = compIdByCell[hole[0]];
            if (parentId <= 0 || areaMm2 > compAreasMm2[parentId] * 0.85) continue;

            int minGx = int.MaxValue, maxGx = int.MinValue;
            int minGy = int.MaxValue, maxGy = int.MinValue;
            foreach (var idx in hole)
            {
                int gx = idx % gridW;
                int gy = idx / gridW;
                if (gx < minGx) minGx = gx;
                if (gx > maxGx) maxGx = gx;
                if (gy < minGy) minGy = gy;
                if (gy > maxGy) maxGy = gy;
            }

            const int localPad = 2;
            int subW = (maxGx - minGx + 1) + localPad * 2;
            int subH = (maxGy - minGy + 1) + localPad * 2;
            int subLen = subW * subH;
            var holeSubMask = new bool[subLen];
            foreach (var idx in hole)
            {
                int lx = (idx % gridW) - minGx + localPad;
                int ly = (idx / gridW) - minGy + localPad;
                holeSubMask[ly * subW + lx] = true;
            }

            // Simply-connected check: reject background voids that contain floating dark islands (e.g. "2026" inside a plaque)
            var holeExt = MarkExterior4Connected(holeSubMask, subW, subH);
            int islandCells = 0;
            for (int j = 0; j < subLen; j++)
            {
                if (!holeSubMask[j] && !holeExt[j])
                    islandCells++;
            }
            if (islandCells * cellAreaMm2 >= Math.Max(0.5, areaMm2 * 0.02)) continue;

            // Rotation-invariant minimum thickness check via EDT
            var notHoleSub = new bool[subLen];
            for (int j = 0; j < subLen; j++)
                notHoleSub[j] = !holeSubMask[j];
            var dtHole = ComputeSquaredEdt(notHoleSub, subW, subH);
            float maxDist2 = 0f;
            for (int j = 0; j < subLen; j++)
            {
                if (holeSubMask[j] && dtHole[j] > maxDist2)
                    maxDist2 = dtHole[j];
            }
            double maxInscribedDiamMm = 2.0 * Math.Sqrt(maxDist2) * cell;
            if (maxInscribedDiamMm < minInscribedDiamMm) continue;

            // Trace boundary & solidity check
            double subOriginX = originX + (minGx - localPad) * cell;
            double subOriginY = originY + (minGy - localPad) * cell;
            var raw = TraceOuterBoundary(holeSubMask, subW, subH, subOriginX, subOriginY, cell);
            if (raw.Count < 4) continue;

            double polyArea = Math.Abs(ComputeSignedArea(raw));
            double hullArea = Math.Abs(ComputeSignedArea(FramingGenerator.ComputeConvexHull(raw)));
            double solidity = hullArea > 1e-6 ? polyArea / hullArea : 0.0;
            if (solidity < 0.82) continue;

            // Light smoothing + fine RDP preserving crisp 90° slot corners (no Chaikin, no outward offset)
            var smoothed = raw.Count > 12
                ? SmoothClosedPolygonTaubin(raw, iterations: 2, lambda: 0.4, mu: -0.42)
                : raw;
            var simplified = SimplifyClosedPolygonRdp(smoothed, simpEpsMm);
            if (simplified.Count < 3) continue;

            var path64 = new Path64(simplified.Select(p => new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale))));
            var clean = Clipper.SimplifyPath(path64, clipperEpsScaled, true);
            if (clean.Count < 3) clean = path64;
            if (clean.Count >= 3)
                innerCutouts.Add(clean.Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList());
        }

        return innerCutouts;
    }

    private static double ComputeSignedArea(IReadOnlyList<(double X, double Y)> pts)
    {
        int n = pts.Count;
        if (n < 3) return 0.0;
        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % n];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum * 0.5;
    }

    private static List<List<int>> ExtractConnectedComponents(bool[] mask, int w, int h)
    {
        var labels = new int[w * h];
        var components = new List<List<int>>();
        var queue = new Queue<int>();

        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i] || labels[i] != 0) continue;
            int compId = components.Count + 1;
            var cells = new List<int>();
            labels[i] = compId;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                int idx = queue.Dequeue();
                cells.Add(idx);
                int x = idx % w;
                int y = idx / w;

                void Visit(int nIdx)
                {
                    if (mask[nIdx] && labels[nIdx] == 0)
                    {
                        labels[nIdx] = compId;
                        queue.Enqueue(nIdx);
                    }
                }

                if (x > 0) Visit(idx - 1);
                if (x + 1 < w) Visit(idx + 1);
                if (y > 0) Visit(idx - w);
                if (y + 1 < h) Visit(idx + w);
            }
            components.Add(cells);
        }
        return components;
    }

    private static float[] ComputeSquaredEdt(bool[] seed, int w, int h)
    {
        const float Inf = 1e12f;
        var dt = new float[w * h];
        for (int i = 0; i < dt.Length; i++)
            dt[i] = seed[i] ? 0f : Inf;

        int maxN = Math.Max(w, h);
        var f = new float[maxN];
        var d = new float[maxN];
        var v = new int[maxN];
        var z = new float[maxN + 1];

        // Vertical pass
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
                f[y] = dt[y * w + x];
            Edt1D(f, d, v, z, h);
            for (int y = 0; y < h; y++)
                dt[y * w + x] = d[y];
        }

        // Horizontal pass
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
                f[x] = dt[row + x];
            Edt1D(f, d, v, z, w);
            for (int x = 0; x < w; x++)
                dt[row + x] = d[x];
        }

        return dt;
    }

    private static void Edt1D(float[] f, float[] d, int[] v, float[] z, int n)
    {
        int k = 0;
        v[0] = 0;
        z[0] = float.NegativeInfinity;
        z[1] = float.PositiveInfinity;

        for (int q = 1; q < n; q++)
        {
            float s;
            while (true)
            {
                int r = v[k];
                s = ((f[q] + (float)q * q) - (f[r] + (float)r * r)) / (2f * (q - r));
                if (s <= z[k] && k > 0)
                    k--;
                else
                    break;
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = float.PositiveInfinity;
        }

        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            float dx = q - v[k];
            d[q] = dx * dx + f[v[k]];
        }
    }

    private static bool[] MarkExterior4Connected(bool[] occupied, int w, int h)
    {
        var exterior = new bool[w * h];
        if (occupied[0]) return exterior;

        var queue = new Queue<int>();
        exterior[0] = true;
        queue.Enqueue(0);

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            int x = idx % w;
            int y = idx / w;

            if (x > 0 && !occupied[idx - 1] && !exterior[idx - 1]) { exterior[idx - 1] = true; queue.Enqueue(idx - 1); }
            if (x + 1 < w && !occupied[idx + 1] && !exterior[idx + 1]) { exterior[idx + 1] = true; queue.Enqueue(idx + 1); }
            if (y > 0 && !occupied[idx - w] && !exterior[idx - w]) { exterior[idx - w] = true; queue.Enqueue(idx - w); }
            if (y + 1 < h && !occupied[idx + w] && !exterior[idx + w]) { exterior[idx + w] = true; queue.Enqueue(idx + w); }
        }
        return exterior;
    }

    private static bool BridgeDisconnectedComponents(bool[] mask, int w, int h, int radiusCells)
    {
        var labels = new int[w * h];
        var components = new List<List<int>>();
        var queue = new Queue<int>();

        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i] || labels[i] != 0) continue;
            int compId = components.Count + 1;
            var cells = new List<int>();
            labels[i] = compId;
            queue.Enqueue(i);

            while (queue.Count > 0)
            {
                int idx = queue.Dequeue();
                cells.Add(idx);
                int x = idx % w;
                int y = idx / w;

                void Visit(int nIdx)
                {
                    if (mask[nIdx] && labels[nIdx] == 0)
                    {
                        labels[nIdx] = compId;
                        queue.Enqueue(nIdx);
                    }
                }

                if (x > 0) Visit(idx - 1);
                if (x + 1 < w) Visit(idx + 1);
                if (y > 0) Visit(idx - w);
                if (y + 1 < h) Visit(idx + w);
            }
            components.Add(cells);
        }

        if (components.Count <= 1) return false;

        List<int> ExtractBoundary(List<int> compCells)
        {
            var b = new List<int>();
            foreach (int idx in compCells)
            {
                int x = idx % w;
                int y = idx / w;
                if (x == 0 || x + 1 == w || y == 0 || y + 1 == h ||
                    !mask[idx - 1] || !mask[idx + 1] || !mask[idx - w] || !mask[idx + w])
                {
                    b.Add(idx);
                }
            }
            return b;
        }

        // Start from largest component and iteratively bridge closest remaining component
        int mainIdx = 0;
        for (int i = 1; i < components.Count; i++)
        {
            if (components[i].Count > components[mainIdx].Count)
                mainIdx = i;
        }

        var mergedBoundary = ExtractBoundary(components[mainIdx]);
        var remaining = new List<List<int>>();
        for (int i = 0; i < components.Count; i++)
        {
            if (i != mainIdx)
                remaining.Add(ExtractBoundary(components[i]));
        }

        while (remaining.Count > 0)
        {
            int bestComp = 0;
            int bestA = mergedBoundary[0];
            int bestB = remaining[0][0];
            long bestDist2 = long.MaxValue;

            for (int r = 0; r < remaining.Count; r++)
            {
                var cand = remaining[r];
                int stepM = Math.Max(1, mergedBoundary.Count / 600);
                int stepC = Math.Max(1, cand.Count / 300);
                for (int im = 0; im < mergedBoundary.Count; im += stepM)
                {
                    int a = mergedBoundary[im];
                    int ax = a % w, ay = a / w;
                    for (int ic = 0; ic < cand.Count; ic += stepC)
                    {
                        int b = cand[ic];
                        int dx = (b % w) - ax;
                        int dy = (b / w) - ay;
                        long d2 = (long)dx * dx + (long)dy * dy;
                        if (d2 < bestDist2)
                        {
                            bestDist2 = d2;
                            bestComp = r;
                            bestA = a;
                            bestB = b;
                        }
                    }
                }
            }

            // Paint thick 4-connected bridge between bestA and bestB
            int x0 = bestA % w, y0 = bestA / w;
            int x1 = bestB % w, y1 = bestB / w;
            int bridgeSteps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(bestDist2) * 2.0));
            int r2 = radiusCells * radiusCells;
            for (int s = 0; s <= bridgeSteps; s++)
            {
                double t = s / (double)bridgeSteps;
                int cx = (int)Math.Round(x0 + (x1 - x0) * t);
                int cy = (int)Math.Round(y0 + (y1 - y0) * t);
                for (int oy = -radiusCells; oy <= radiusCells; oy++)
                {
                    int gy = Math.Clamp(cy + oy, 1, h - 2);
                    for (int ox = -radiusCells; ox <= radiusCells; ox++)
                    {
                        if (ox * ox + oy * oy > r2) continue;
                        int gx = Math.Clamp(cx + ox, 1, w - 2);
                        int idx = gy * w + gx;
                        if (!mask[idx])
                        {
                            mask[idx] = true;
                            mergedBoundary.Add(idx);
                        }
                    }
                }
            }

            mergedBoundary.AddRange(remaining[bestComp]);
            remaining.RemoveAt(bestComp);
        }

        return true;
    }

    private readonly record struct GridEdge(int ToX, int ToY, int Dir);

    private static List<(double X, double Y)> TraceOuterBoundary(bool[] mask, int w, int h, double originX, double originY, double cell)
    {
        static long Key(int vx, int vy) => ((long)vx << 32) | (uint)vy;

        var outgoing = new Dictionary<long, List<GridEdge>>();
        void AddEdge(int fx, int fy, int tx, int ty, int dir)
        {
            long k = Key(fx, fy);
            if (!outgoing.TryGetValue(k, out var list))
            {
                list = new List<GridEdge>(2);
                outgoing[k] = list;
            }
            list.Add(new GridEdge(tx, ty, dir));
        }

        int startVx = int.MaxValue, startVy = int.MaxValue;
        for (int gy = 1; gy < h - 1; gy++)
        {
            for (int gx = 1; gx < w - 1; gx++)
            {
                if (!mask[gy * w + gx]) continue;
                bool emptyBottom = !mask[(gy - 1) * w + gx];
                bool emptyRight = !mask[gy * w + gx + 1];
                bool emptyTop = !mask[(gy + 1) * w + gx];
                bool emptyLeft = !mask[gy * w + gx - 1];

                if (emptyBottom) AddEdge(gx, gy, gx + 1, gy, 0);
                if (emptyRight) AddEdge(gx + 1, gy, gx + 1, gy + 1, 1);
                if (emptyTop) AddEdge(gx + 1, gy + 1, gx, gy + 1, 2);
                if (emptyLeft) AddEdge(gx, gy + 1, gx, gy, 3);

                if (emptyBottom || emptyRight || emptyTop || emptyLeft)
                {
                    if (gy < startVy || (gy == startVy && gx < startVx))
                    {
                        startVy = gy;
                        startVx = gx;
                    }
                }
            }
        }

        if (outgoing.Count < 3 || startVy == int.MaxValue)
            return new List<(double X, double Y)>();

        var result = new List<(double X, double Y)>(outgoing.Count);
        int curX = startVx, curY = startVy;
        int prevDir = 3; // Arriving downward into bottom-left start corner
        int maxSteps = outgoing.Count * 2 + 16;

        for (int step = 0; step < maxSteps; step++)
        {
            result.Add((originX + curX * cell, originY + curY * cell));
            if (!outgoing.TryGetValue(Key(curX, curY), out var edges) || edges.Count == 0)
                break;

            GridEdge chosen;
            if (edges.Count == 1)
            {
                chosen = edges[0];
                edges.RemoveAt(0);
            }
            else
            {
                // On diagonal vertex crossings, prefer sharpest right turn (exterior CCW perimeter)
                int[] prefDirs = { (prevDir + 3) % 4, prevDir, (prevDir + 1) % 4, (prevDir + 2) % 4 };
                int chosenIdx = 0;
                int bestRank = int.MaxValue;
                for (int i = 0; i < edges.Count; i++)
                {
                    int rank = Array.IndexOf(prefDirs, edges[i].Dir);
                    if (rank >= 0 && rank < bestRank)
                    {
                        bestRank = rank;
                        chosenIdx = i;
                    }
                }
                chosen = edges[chosenIdx];
                edges.RemoveAt(chosenIdx);
            }

            curX = chosen.ToX;
            curY = chosen.ToY;
            prevDir = chosen.Dir;

            if (curX == startVx && curY == startVy)
                break;
        }

        return result;
    }

    private static List<(double X, double Y)> SmoothClosedPolygonTaubin(IReadOnlyList<(double X, double Y)> pts, int iterations, double lambda, double mu)
    {
        if (pts.Count < 4) return pts.ToList();
        var cur = pts.ToList();

        static List<(double X, double Y)> LaplacianStep(List<(double X, double Y)> src, double factor)
        {
            int n = src.Count;
            var next = new List<(double X, double Y)>(n);
            for (int i = 0; i < n; i++)
            {
                var prev = src[(i - 1 + n) % n];
                var mid = src[i];
                var nxt = src[(i + 1) % n];
                double avgX = (prev.X + nxt.X) * 0.5;
                double avgY = (prev.Y + nxt.Y) * 0.5;
                next.Add((mid.X + factor * (avgX - mid.X), mid.Y + factor * (avgY - mid.Y)));
            }
            return next;
        }

        for (int it = 0; it < iterations; it++)
        {
            cur = LaplacianStep(cur, lambda);
            cur = LaplacianStep(cur, mu);
        }
        return cur;
    }

    private static List<(double X, double Y)> RefineCurvesChaikin(IReadOnlyList<(double X, double Y)> pts, double minTurnDeg)
    {
        int n = pts.Count;
        if (n < 4) return pts.ToList();

        double cosThreshold = Math.Cos(minTurnDeg * Math.PI / 180.0);
        var result = new List<(double X, double Y)>(n * 2);

        for (int i = 0; i < n; i++)
        {
            var prev = pts[(i - 1 + n) % n];
            var cur = pts[i];
            var next = pts[(i + 1) % n];

            double v1x = cur.X - prev.X, v1y = cur.Y - prev.Y;
            double v2x = next.X - cur.X, v2y = next.Y - cur.Y;
            double len1 = Math.Sqrt(v1x * v1x + v1y * v1y);
            double len2 = Math.Sqrt(v2x * v2x + v2y * v2y);

            if (len1 < 1e-6 || len2 < 1e-6)
            {
                result.Add(cur);
                continue;
            }

            double cosAngle = (v1x * v2x + v1y * v2y) / (len1 * len2);
            if (cosAngle < cosThreshold)
            {
                // Bounded corner chamfer so sharp 90° corners on long straight edges stay crisp
                double pull1 = Math.Min(0.22 * len1, 0.55);
                double pull2 = Math.Min(0.22 * len2, 0.55);
                double t1 = pull1 / len1;
                double t2 = pull2 / len2;
                result.Add((cur.X - v1x * t1, cur.Y - v1y * t1));
                result.Add((cur.X + v2x * t2, cur.Y + v2y * t2));
            }
            else
            {
                result.Add(cur);
            }
        }
        return result;
    }

    private static List<(double X, double Y)> SimplifyClosedPolygonRdp(IReadOnlyList<(double X, double Y)> pts, double epsilon)
    {
        if (pts.Count <= 4) return pts.ToList();

        // Split closed ring at farthest vertex from index 0
        int splitIdx = 1;
        double maxDist2 = -1;
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[0].X;
            double dy = pts[i].Y - pts[0].Y;
            double d2 = dx * dx + dy * dy;
            if (d2 > maxDist2) { maxDist2 = d2; splitIdx = i; }
        }

        var firstHalf = new List<(double X, double Y)>(splitIdx + 1);
        for (int i = 0; i <= splitIdx; i++) firstHalf.Add(pts[i]);

        var secondHalf = new List<(double X, double Y)>(pts.Count - splitIdx + 1);
        for (int i = splitIdx; i < pts.Count; i++) secondHalf.Add(pts[i]);
        secondHalf.Add(pts[0]);

        var r1 = RdpOpen(firstHalf, epsilon);
        var r2 = RdpOpen(secondHalf, epsilon);

        var merged = new List<(double X, double Y)>(r1.Count + r2.Count);
        for (int i = 0; i < r1.Count - 1; i++) merged.Add(r1[i]);
        for (int i = 0; i < r2.Count - 1; i++) merged.Add(r2[i]);
        return merged;
    }

    private static List<(double X, double Y)> RdpOpen(IReadOnlyList<(double X, double Y)> pts, double epsilon)
    {
        if (pts.Count <= 2) return pts.ToList();

        double maxDist = 0;
        int index = 0;
        var a = pts[0];
        var b = pts[^1];
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);

        for (int i = 1; i < pts.Count - 1; i++)
        {
            double d = len < 1e-9
                ? Math.Sqrt(Math.Pow(pts[i].X - a.X, 2) + Math.Pow(pts[i].Y - a.Y, 2))
                : Math.Abs(dx * (pts[i].Y - a.Y) - dy * (pts[i].X - a.X)) / len;
            if (d > maxDist) { maxDist = d; index = i; }
        }

        if (maxDist > epsilon)
        {
            var left = RdpOpen(pts.Take(index + 1).ToList(), epsilon);
            var right = RdpOpen(pts.Skip(index).ToList(), epsilon);
            var combined = new List<(double X, double Y)>(left.Count + right.Count - 1);
            for (int i = 0; i < left.Count - 1; i++) combined.Add(left[i]);
            combined.AddRange(right);
            return combined;
        }

        return new List<(double X, double Y)> { a, b };
    }

    private static List<(double X, double Y)> BuildRoundedRect(double x, double y, double w, double h, double r)
    {
        if (r <= 0.05)
            return new List<(double, double)> { (x, y), (x + w, y), (x + w, y + h), (x, y + h) };

        var pts = new List<(double, double)>();
        void Arc(double acx, double acy, double a0, double a1)
        {
            const int segs = 12;
            for (int i = 0; i <= segs; i++)
            {
                double a = (a0 + (a1 - a0) * (i / (double)segs)) * Math.PI / 180.0;
                pts.Add((acx + r * Math.Cos(a), acy + r * Math.Sin(a)));
            }
        }
        Arc(x + w - r, y + r, -90, 0);
        Arc(x + w - r, y + h - r, 0, 90);
        Arc(x + r, y + h - r, 90, 180);
        Arc(x + r, y + r, 180, 270);
        return pts;
    }

    private static List<(double X, double Y)> BuildEllipse(double cx, double cy, double rx, double ry, int steps = 72)
    {
        var pts = new List<(double, double)>(steps);
        for (int i = 0; i < steps; i++)
        {
            double a = (2.0 * Math.PI * i) / steps;
            pts.Add((cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
        }
        return pts;
    }
}
