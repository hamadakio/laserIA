using System.Globalization;
using System.Text;
using Clipper2Lib;

namespace LaserIA.Cam.Vector;

public sealed record NestPart(
    string Id,
    List<(double X, double Y)> OuterPolygon,
    List<List<(double X, double Y)>>? InternalCutouts = null);

public sealed record PlacedNestPart(
    string Id,
    int SheetIndex,
    double OffsetXMm,
    double OffsetYMm,
    double RotationDeg,
    List<(double X, double Y)> TransformedOuter,
    List<List<(double X, double Y)>> TransformedInternals);

public sealed class NestRequest
{
    public List<NestPart> Parts { get; set; } = new();
    public double SheetWidthMm { get; set; } = 400.0;
    public double SheetHeightMm { get; set; } = 400.0;
    public double SheetMarginMm { get; set; } = 5.0;
    public double PartSpacingMm { get; set; } = 3.0;
    public double RotationStepDeg { get; set; } = 90.0; // 15, 30, 45, 90, 180, 360
    public int SelectedSheetIndex { get; set; } = 0;
    public int CutSpeedMmMin { get; set; } = 220;
    public int CutPowerPct { get; set; } = 95;
    public int Passes { get; set; } = 1;
    public bool AirAssist { get; set; } = true;
    public int MaxPwm { get; set; } = 1000;
}

public sealed record NestResult(
    List<PlacedNestPart> Placements,
    int SheetCount,
    double UtilizationPercent,
    double TotalPartsAreaMm2,
    double SheetAreaMm2,
    string SelectedSheetGCode);

public static class TrueShapeNester
{
    private const double Scale = 1000.0;

    public static NestResult Nest(NestRequest req)
    {
        var validParts = req.Parts.Where(p => p.OuterPolygon.Count >= 3).ToList();
        if (validParts.Count == 0)
            throw new InvalidOperationException("Nenhuma peça válida para aninhamento.");

        double sheetW = Math.Clamp(req.SheetWidthMm, 20.0, 3000.0);
        double sheetH = Math.Clamp(req.SheetHeightMm, 20.0, 3000.0);
        double margin = Math.Clamp(req.SheetMarginMm, 0.0, Math.Min(sheetW, sheetH) * 0.25);
        double spacing = Math.Clamp(req.PartSpacingMm, 0.0, 30.0);
        double rotStep = Math.Clamp(req.RotationStepDeg, 15.0, 360.0);
        double usableMinX = margin, usableMinY = margin;
        double usableMaxX = sheetW - margin, usableMaxY = sheetH - margin;
        double halfSpace = spacing * 0.5;

        var angles = new List<double>();
        for (double a = 0.0; a < 360.0 - 0.1; a += rotStep) angles.Add(a);
        if (angles.Count == 0) angles.Add(0.0);

        // Sort largest area first for highest packing density
        var sorted = validParts
            .Select(p => (Part: p, Area: Math.Abs(ComputeSignedArea(p.OuterPolygon))))
            .OrderByDescending(x => x.Area)
            .ToList();

        double totalArea = sorted.Sum(x => x.Area);
        var sheets = new List<List<(Path64 Inflated, double MinX, double MaxX, double MinY, double MaxY)>>();
        var placements = new List<PlacedNestPart>(sorted.Count);

        double gridStep = Math.Max(2.0, Math.Min(sheetW, sheetH) / 60.0);

        foreach (var (part, _) in sorted)
        {
            // Precompute normalized + rotated candidates
            var rotOptions = angles.Select(deg =>
            {
                var rotOuter = RotateNormalize(part.OuterPolygon, deg, out var pivotCx, out var pivotCy, out var shiftX, out var shiftY);
                var p64 = ToPath64(rotOuter);
                if (Clipper.Area(p64) < 0) p64.Reverse();
                var inflatedPaths = halfSpace > 0.05
                    ? Clipper.InflatePaths(new Paths64 { p64 }, halfSpace * Scale, JoinType.Miter, EndType.Polygon)
                    : new Paths64 { p64 };
                var colPath = inflatedPaths.Count > 0 ? inflatedPaths.OrderByDescending(p => Math.Abs(Clipper.Area(p))).First() : p64;
                double w = rotOuter.Max(p => p.X);
                double h = rotOuter.Max(p => p.Y);
                return (Deg: deg, Outer: rotOuter, ColPath: colPath, W: w, H: h, PivotCx: pivotCx, PivotCy: pivotCy, ShiftX: shiftX, ShiftY: shiftY);
            }).ToList();

            bool placed = false;
            for (int si = 0; si < sheets.Count && !placed; si++)
            {
                if (TryPlaceOnSheet(sheets[si], rotOptions, usableMinX, usableMinY, usableMaxX, usableMaxY, gridStep, out var hit))
                {
                    placed = true;
                    AddPlacement(si, part, hit, sheets[si], placements);
                }
            }

            if (!placed)
            {
                var newSheet = new List<(Path64, double, double, double, double)>();
                sheets.Add(newSheet);
                int si = sheets.Count - 1;
                if (TryPlaceOnSheet(newSheet, rotOptions, usableMinX, usableMinY, usableMaxX, usableMaxY, gridStep, out var hit))
                {
                    AddPlacement(si, part, hit, newSheet, placements);
                }
                else
                {
                    // Fallback: force place at origin on new sheet
                    var opt = rotOptions[0];
                    AddPlacement(si, part, (opt, usableMinX, usableMinY), newSheet, placements);
                }
            }
        }

        int selSheet = Math.Clamp(req.SelectedSheetIndex, 0, Math.Max(0, sheets.Count - 1));
        string gcode = EmitSheetGCode(placements.Where(p => p.SheetIndex == selSheet).ToList(), selSheet, sheetW, sheetH, req);
        double totalSheetArea = Math.Max(1.0, sheets.Count * sheetW * sheetH);
        double utilPct = Math.Clamp((totalArea / totalSheetArea) * 100.0, 0.0, 100.0);

        return new NestResult(
            placements,
            Math.Max(1, sheets.Count),
            Math.Round(utilPct, 2),
            Math.Round(totalArea, 2),
            Math.Round(sheetW * sheetH, 2),
            gcode);
    }

    private static bool TryPlaceOnSheet(
        List<(Path64 Inflated, double MinX, double MaxX, double MinY, double MaxY)> sheetItems,
        List<(double Deg, List<(double X, double Y)> Outer, Path64 ColPath, double W, double H, double PivotCx, double PivotCy, double ShiftX, double ShiftY)> rotOptions,
        double minX, double minY, double maxX, double maxY, double gridStep,
        out ((double Deg, List<(double X, double Y)> Outer, Path64 ColPath, double W, double H, double PivotCx, double PivotCy, double ShiftX, double ShiftY) Opt, double Ox, double Oy) result)
    {
        result = default;
        double bestScore = double.MaxValue;
        bool found = false;

        foreach (var opt in rotOptions)
        {
            if (opt.W > (maxX - minX) + 1e-4 || opt.H > (maxY - minY) + 1e-4)
                continue;

            // Generate candidate X/Y coordinates: sheet origin + right/top edges of existing items + uniform grid
            var candYs = new SortedSet<double> { minY };
            var candXs = new SortedSet<double> { minX };
            foreach (var it in sheetItems)
            {
                if (it.MaxY >= minY && it.MaxY + opt.H <= maxY) candYs.Add(Math.Round(it.MaxY, 2));
                if (it.MaxX >= minX && it.MaxX + opt.W <= maxX) candXs.Add(Math.Round(it.MaxX, 2));
            }
            for (double y = minY; y <= maxY - opt.H + 1e-3; y += gridStep) candYs.Add(Math.Round(y, 2));
            for (double x = minX; x <= maxX - opt.W + 1e-3; x += gridStep) candXs.Add(Math.Round(x, 2));

            foreach (double cy in candYs)
            {
                if (cy + opt.H > maxY + 1e-3) break;
                // Lower-left score shortcut: if already worse than best, stop scanning higher Y
                if (found && cy * 10.0 > bestScore) break;

                foreach (double cx in candXs)
                {
                    if (cx + opt.W > maxX + 1e-3) break;
                    double score = cy * 10.0 + cx;
                    if (found && score >= bestScore) continue;

                    double testMinX = cx, testMaxX = cx + opt.W, testMinY = cy, testMaxY = cy + opt.H;
                    var shifted = ShiftPath64(opt.ColPath, cx, cy);

                    bool collides = false;
                    foreach (var existing in sheetItems)
                    {
                        if (testMaxX <= existing.MinX || testMinX >= existing.MaxX ||
                            testMaxY <= existing.MinY || testMinY >= existing.MaxY)
                            continue;

                        var inter = Clipper.Intersect(new Paths64 { shifted }, new Paths64 { existing.Inflated }, FillRule.NonZero);
                        if (inter.Any(p => Math.Abs(Clipper.Area(p)) > 1e3))
                        {
                            collides = true;
                            break;
                        }
                    }

                    if (!collides)
                    {
                        bestScore = score;
                        result = (opt, cx, cy);
                        found = true;
                        break; // first valid X at this Y is optimal
                    }
                }
            }
        }

        return found;
    }

    private static void AddPlacement(
        int sheetIdx,
        NestPart part,
        ((double Deg, List<(double X, double Y)> Outer, Path64 ColPath, double W, double H, double PivotCx, double PivotCy, double ShiftX, double ShiftY) Opt, double Ox, double Oy) hit,
        List<(Path64 Inflated, double MinX, double MaxX, double MinY, double MaxY)> sheetItems,
        List<PlacedNestPart> placements)
    {
        var (opt, ox, oy) = hit;
        var shiftedCol = ShiftPath64(opt.ColPath, ox, oy);
        var bounds = Clipper.GetBounds(shiftedCol);
        sheetItems.Add((shiftedCol, bounds.left / Scale, bounds.right / Scale, bounds.top / Scale, bounds.bottom / Scale));

        var txOuter = opt.Outer.Select(p => (p.X + ox, p.Y + oy)).ToList();
        var txInternals = new List<List<(double X, double Y)>>();
        if (part.InternalCutouts != null)
        {
            double rad = opt.Deg * Math.PI / 180.0;
            double cos = Math.Cos(rad), sin = Math.Sin(rad);
            foreach (var inner in part.InternalCutouts)
            {
                txInternals.Add(inner.Select(p =>
                {
                    double rx = (p.X - opt.PivotCx) * cos - (p.Y - opt.PivotCy) * sin + opt.ShiftX + ox;
                    double ry = (p.X - opt.PivotCx) * sin + (p.Y - opt.PivotCy) * cos + opt.ShiftY + oy;
                    return (rx, ry);
                }).ToList());
            }
        }

        placements.Add(new PlacedNestPart(part.Id, sheetIdx, Math.Round(ox, 3), Math.Round(oy, 3), opt.Deg, txOuter, txInternals));
    }

    private static List<(double X, double Y)> RotateNormalize(
        List<(double X, double Y)> poly, double deg,
        out double pivotCx, out double pivotCy, out double shiftX, out double shiftY)
    {
        pivotCx = (poly.Min(p => p.X) + poly.Max(p => p.X)) * 0.5;
        pivotCy = (poly.Min(p => p.Y) + poly.Max(p => p.Y)) * 0.5;
        double rad = deg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double cx = pivotCx, cy = pivotCy;

        var rotated = poly.Select(p => (
            X: (p.X - cx) * cos - (p.Y - cy) * sin,
            Y: (p.X - cx) * sin + (p.Y - cy) * cos
        )).ToList();

        double minX = rotated.Min(p => p.X);
        double minY = rotated.Min(p => p.Y);
        shiftX = -minX;
        shiftY = -minY;
        double sx = shiftX, sy = shiftY;
        return rotated.Select(p => (p.X + sx, p.Y + sy)).ToList();
    }

    private static Path64 ToPath64(List<(double X, double Y)> poly)
    {
        var p = new Path64(poly.Count);
        foreach (var (x, y) in poly)
            p.Add(new Point64((long)Math.Round(x * Scale), (long)Math.Round(y * Scale)));
        return p;
    }

    private static Path64 ShiftPath64(Path64 src, double dx, double dy)
    {
        long lx = (long)Math.Round(dx * Scale);
        long ly = (long)Math.Round(dy * Scale);
        var res = new Path64(src.Count);
        foreach (var pt in src) res.Add(new Point64(pt.X + lx, pt.Y + ly));
        return res;
    }

    private static double ComputeSignedArea(List<(double X, double Y)> poly)
    {
        double area = 0.0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            area += a.X * b.Y - b.X * a.Y;
        }
        return area * 0.5;
    }

    private static string EmitSheetGCode(List<PlacedNestPart> parts, int sheetIdx, double w, double h, NestRequest req)
    {
        int speed = Math.Clamp(req.CutSpeedMmMin, 20, 15000);
        int sVal = (int)Math.Round((Math.Clamp(req.CutPowerPct, 1, 100) / 100.0) * Math.Max(1, req.MaxPwm));
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA True-Shape Nesting (Chapa {0} | {1} peças | {2:0}x{3:0}mm) ===",
            sheetIdx + 1, parts.Count, w, h));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M8");

        for (int pass = 1; pass <= Math.Clamp(req.Passes, 1, 15); pass++)
        {
            foreach (var p in parts)
            {
                foreach (var inner in p.TransformedInternals)
                    QuickShapesGenerator.EmitLoop(sb, inner, speed, sVal, "M3");
                QuickShapesGenerator.EmitLoop(sb, p.TransformedOuter, speed, sVal, "M3");
            }
        }

        sb.AppendLine("M5 S0");
        if (req.AirAssist) sb.AppendLine("M9");
        return sb.ToString();
    }
}
