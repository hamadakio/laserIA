using System.Globalization;
using Clipper2Lib;

namespace LaserIA.Cam.Vector;

public static class VectorPathOptimizer
{
    private const double ClipperScale = 1000.0;

    public static List<List<(double X, double Y)>> OptimizePolylines(
        IEnumerable<List<(double X, double Y)>> polylines,
        bool allowReversal = true,
        double startX = 0.0,
        double startY = 0.0)
    {
        var remaining = polylines.Where(p => p.Count >= 2).ToList();
        if (remaining.Count <= 1) return remaining;

        var ordered = new List<List<(double X, double Y)>>(remaining.Count);
        double curX = startX, curY = startY;

        while (remaining.Count > 0)
        {
            int bestIdx = 0;
            bool bestReverse = false;
            double bestDistSq = double.MaxValue;

            for (int i = 0; i < remaining.Count; i++)
            {
                var p = remaining[i];
                var first = p[0];
                double dStart = DistSq(curX, curY, first.X, first.Y);
                if (dStart < bestDistSq)
                {
                    bestDistSq = dStart;
                    bestIdx = i;
                    bestReverse = false;
                }

                if (allowReversal)
                {
                    var last = p[^1];
                    double dEnd = DistSq(curX, curY, last.X, last.Y);
                    if (dEnd < bestDistSq)
                    {
                        bestDistSq = dEnd;
                        bestIdx = i;
                        bestReverse = true;
                    }
                }
            }

            var chosen = remaining[bestIdx];
            remaining.RemoveAt(bestIdx);
            if (bestReverse)
                chosen = Enumerable.Reverse(chosen).ToList();

            ordered.Add(chosen);
            curX = chosen[^1].X;
            curY = chosen[^1].Y;
        }

        return ordered;
    }

    public static List<SvgShapeItem> OptimizeSvgShapes(List<SvgShapeItem> shapes, double startX = 0.0, double startY = 0.0)
    {
        var remaining = shapes.Where(s => s.Points.Count >= 2).ToList();
        if (remaining.Count <= 1) return remaining;

        var ordered = new List<SvgShapeItem>(remaining.Count);
        double curX = startX, curY = startY;

        while (remaining.Count > 0)
        {
            int bestIdx = 0;
            bool bestReverse = false;
            double bestDistSq = double.MaxValue;

            for (int i = 0; i < remaining.Count; i++)
            {
                var s = remaining[i];
                double dStart = DistSq(curX, curY, s.Points[0].X, s.Points[0].Y);
                if (dStart < bestDistSq)
                {
                    bestDistSq = dStart;
                    bestIdx = i;
                    bestReverse = false;
                }
                if (!s.Closed)
                {
                    var last = s.Points[^1];
                    double dEnd = DistSq(curX, curY, last.X, last.Y);
                    if (dEnd < bestDistSq)
                    {
                        bestDistSq = dEnd;
                        bestIdx = i;
                        bestReverse = true;
                    }
                }
            }

            var chosen = remaining[bestIdx];
            remaining.RemoveAt(bestIdx);
            if (bestReverse)
                chosen = chosen with { Points = Enumerable.Reverse(chosen.Points).ToList() };

            ordered.Add(chosen);
            var endPt = chosen.Closed ? chosen.Points[0] : chosen.Points[^1];
            curX = endPt.X;
            curY = endPt.Y;
        }

        return ordered;
    }

    public static List<List<(double X, double Y)>> ApplyKerfOffset(
        IReadOnlyList<List<(double X, double Y)>> polygons,
        double offsetMm)
    {
        if (Math.Abs(offsetMm) < 1e-4 || polygons.Count == 0)
            return polygons.ToList();

        var output = new List<List<(double X, double Y)>>(polygons.Count);
        foreach (var poly in polygons)
        {
            if (poly.Count < 3)
            {
                output.Add(poly);
                continue;
            }

            var path = new Path64(poly.Count);
            foreach (var (x, y) in poly)
                path.Add(new Point64((long)Math.Round(x * ClipperScale), (long)Math.Round(y * ClipperScale)));

            // Ensure consistent positive orientation before inflating so outward/inward offset is reliable
            if (Clipper.Area(path) < 0)
                path.Reverse();

            var inflated = Clipper.InflatePaths(new Paths64 { path }, offsetMm * ClipperScale, JoinType.Round, EndType.Polygon);
            if (inflated.Count == 0)
            {
                // Fallback if negative kerf collapsed a tiny cutout
                output.Add(poly);
                continue;
            }

            foreach (var resPath in inflated)
            {
                if (resPath.Count >= 3)
                    output.Add(resPath.Select(pt => (pt.X / ClipperScale, pt.Y / ClipperScale)).ToList());
            }
        }
        return output;
    }

    public sealed record CutProcessOptions(
        int TabCount = 0,
        double TabWidthMm = 2.0,
        double LeadInMm = 0.0,
        double LeadOutMm = 0.0,
        double OvercutMm = 0.0,
        double PerforationCutMm = 0.0,
        double PerforationGapMm = 0.0,
        bool IsInnerContour = false);

    public static void EmitClosedLoopWithTabs(
        Action<string> emitLine,
        IReadOnlyList<(double X, double Y)> poly,
        int sVal,
        string laserMode,
        int tabCount,
        double tabWidthMm) =>
        EmitClosedLoopAdvanced(emitLine, poly, sVal, laserMode, new CutProcessOptions(tabCount, tabWidthMm));

    public static void EmitClosedLoopAdvanced(
        Action<string> emitLine,
        IReadOnlyList<(double X, double Y)> poly,
        int sVal,
        string laserMode,
        CutProcessOptions opts)
    {
        if (poly.Count < 3) return;

        // Build closed edge list and total perimeter
        double perimeter = 0.0;
        double signedArea2 = 0.0;
        var edges = new List<((double X, double Y) A, (double X, double Y) B, double StartDist, double Len)>(poly.Count);
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            signedArea2 += a.X * b.Y - b.X * a.Y;
            double len = Math.Sqrt(DistSq(a.X, a.Y, b.X, b.Y));
            if (len < 1e-6) continue;
            edges.Add((a, b, perimeter, len));
            perimeter += len;
        }

        if (edges.Count == 0) return;

        // Compute waste-side unit normal at polygon start vertex
        var (nx, ny) = ComputeWasteSideNormal(edges[0].A, edges[0].B, signedArea2 >= 0, opts.IsInnerContour);
        var startPt = edges[0].A;

        // Lead-in rapid move to waste side
        if (opts.LeadInMm > 0.05)
        {
            double lix = startPt.X + nx * opts.LeadInMm;
            double liy = startPt.Y + ny * opts.LeadInMm;
            emitLine($"G0 X{Fmt(lix)} Y{Fmt(liy)} S0");
            emitLine($"{laserMode} S{sVal}");
            emitLine($"G1 X{Fmt(startPt.X)} Y{Fmt(startPt.Y)}");
        }
        else
        {
            emitLine($"G0 X{Fmt(startPt.X)} Y{Fmt(startPt.Y)} S0");
            emitLine($"{laserMode} S{sVal}");
        }

        // Build combined laser-off intervals (Tabs + Perforation gaps)
        var offIntervals = new List<(double Start, double End)>();
        if (opts.TabCount > 0 && opts.TabWidthMm > 0.1 && perimeter >= opts.TabWidthMm * opts.TabCount * 2.5)
        {
            for (int k = 0; k < opts.TabCount; k++)
            {
                double center = (k + 0.5) * perimeter / opts.TabCount;
                double ts = Math.Max(0.0, center - opts.TabWidthMm * 0.5);
                double te = Math.Min(perimeter, center + opts.TabWidthMm * 0.5);
                if (te > ts + 0.05) offIntervals.Add((ts, te));
            }
        }

        if (opts.PerforationCutMm > 0.05 && opts.PerforationGapMm > 0.05)
        {
            double d = opts.PerforationCutMm;
            while (d < perimeter - 0.05)
            {
                double gs = d;
                double ge = Math.Min(perimeter, d + opts.PerforationGapMm);
                if (ge > gs + 0.05) offIntervals.Add((gs, ge));
                d += opts.PerforationCutMm + opts.PerforationGapMm;
            }
        }

        // Merge overlapping off intervals
        var mergedOff = MergeIntervals(offIntervals);
        bool laserOn = true;

        if (mergedOff.Count == 0)
        {
            for (int i = 1; i < poly.Count; i++)
                emitLine($"G1 X{Fmt(poly[i].X)} Y{Fmt(poly[i].Y)}");
            emitLine($"G1 X{Fmt(startPt.X)} Y{Fmt(startPt.Y)}");
        }
        else
        {
            int gapIdx = 0;
            foreach (var (a, b, startDist, len) in edges)
            {
                double edgeEnd = startDist + len;
                double cursor = startDist;

                while (gapIdx < mergedOff.Count && mergedOff[gapIdx].Start < edgeEnd)
                {
                    var (ts, te) = mergedOff[gapIdx];
                    if (ts > cursor + 1e-4)
                    {
                        var pCut = Lerp(a, b, (ts - startDist) / len);
                        if (!laserOn)
                        {
                            emitLine($"G0 X{Fmt(pCut.X)} Y{Fmt(pCut.Y)} S0");
                            emitLine($"{laserMode} S{sVal}");
                            laserOn = true;
                        }
                        else
                        {
                            emitLine($"G1 X{Fmt(pCut.X)} Y{Fmt(pCut.Y)}");
                        }
                        cursor = ts;
                    }

                    if (laserOn)
                    {
                        emitLine("M5 S0");
                        laserOn = false;
                    }

                    if (te <= edgeEnd + 1e-4)
                    {
                        var pResume = Lerp(a, b, Math.Clamp((te - startDist) / len, 0.0, 1.0));
                        emitLine($"G0 X{Fmt(pResume.X)} Y{Fmt(pResume.Y)} S0");
                        emitLine($"{laserMode} S{sVal}");
                        laserOn = true;
                        cursor = te;
                        gapIdx++;
                    }
                    else
                    {
                        cursor = edgeEnd;
                        break;
                    }
                }

                if (cursor < edgeEnd - 1e-4)
                {
                    if (laserOn)
                        emitLine($"G1 X{Fmt(b.X)} Y{Fmt(b.Y)}");
                    else
                        emitLine($"G0 X{Fmt(b.X)} Y{Fmt(b.Y)} S0");
                }
            }
        }

        // Overcut past loop closure
        var endPt = startPt;
        if (opts.OvercutMm > 0.02 && mergedOff.Count == 0)
        {
            double remaining = Math.Min(opts.OvercutMm, perimeter);
            if (!laserOn)
            {
                emitLine($"{laserMode} S{sVal}");
                laserOn = true;
            }
            foreach (var (a, b, _, len) in edges)
            {
                if (remaining <= 1e-4) break;
                if (remaining >= len)
                {
                    emitLine($"G1 X{Fmt(b.X)} Y{Fmt(b.Y)}");
                    endPt = b;
                    remaining -= len;
                }
                else
                {
                    endPt = Lerp(a, b, remaining / len);
                    emitLine($"G1 X{Fmt(endPt.X)} Y{Fmt(endPt.Y)}");
                    remaining = 0;
                }
            }
        }

        // Lead-out away into waste side
        if (opts.LeadOutMm > 0.05)
        {
            if (!laserOn)
            {
                emitLine($"{laserMode} S{sVal}");
                laserOn = true;
            }
            double lox = endPt.X + nx * opts.LeadOutMm;
            double loy = endPt.Y + ny * opts.LeadOutMm;
            emitLine($"G1 X{Fmt(lox)} Y{Fmt(loy)}");
        }

        if (laserOn)
            emitLine("M5 S0");
    }

    private static (double Nx, double Ny) ComputeWasteSideNormal(
        (double X, double Y) a,
        (double X, double Y) b,
        bool isCcw,
        bool isInnerContour)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return (0, 1);
        // For CCW outer contour, outward normal is right-hand (dy, -dx).
        // For inner contour (hole), waste side is the interior side (left-hand for CCW).
        bool flip = isCcw ? !isInnerContour : isInnerContour;
        double nx = flip ? dy / len : -dy / len;
        double ny = flip ? -dx / len : dx / len;
        return (nx, ny);
    }

    private static List<(double Start, double End)> MergeIntervals(List<(double Start, double End)> intervals)
    {
        if (intervals.Count <= 1) return intervals;
        intervals.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<(double Start, double End)> { intervals[0] };
        for (int i = 1; i < intervals.Count; i++)
        {
            var cur = intervals[i];
            var last = merged[^1];
            if (cur.Start <= last.End + 1e-4)
                merged[^1] = (last.Start, Math.Max(last.End, cur.End));
            else
                merged.Add(cur);
        }
        return merged;
    }

    private static (double X, double Y) Lerp((double X, double Y) a, (double X, double Y) b, double t) =>
        (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static double DistSq(double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        return dx * dx + dy * dy;
    }

    private static string Fmt(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
