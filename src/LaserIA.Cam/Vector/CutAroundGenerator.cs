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
        var poly = BuildPolygon(doc, bounds, config);

        var commands = new List<GCodeCommand>();
        void Add(string line)
        {
            var c = GCodeParser.ParseLine(line, "CUT", "#F97316", GCodeStepKind.CutAround);
            if (c != null) commands.Add(c);
        }

        int sVal = (int)Math.Round((config.PowerPercent / 100.0) * Math.Max(1, maxPwm));
        Add("; === CutAround (Corte em Volta) ===");
        Add("G90");
        Add("G21");
        Add("M5 S0");
        if (config.AirAssist) Add("M8");
        Add($"F{config.SpeedMmMin}");

        double curZ = 0.0;
        for (int pass = 1; pass <= config.Passes; pass++)
        {
            if (pass > 1 && config.ZStepMm > 0)
            {
                curZ -= config.ZStepMm;
                Add($"G0 Z{curZ.ToString("0.###", CultureInfo.InvariantCulture)}");
            }

            var p0 = poly[0];
            Add($"G0 X{p0.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{p0.Y.ToString("0.###", CultureInfo.InvariantCulture)} S0");
            Add($"{config.LaserMode} S{sVal}");
            for (int i = 1; i < poly.Count; i++)
                Add($"G1 X{poly[i].X.ToString("0.###", CultureInfo.InvariantCulture)} Y{poly[i].Y.ToString("0.###", CultureInfo.InvariantCulture)}");
            Add($"G1 X{p0.X.ToString("0.###", CultureInfo.InvariantCulture)} Y{p0.Y.ToString("0.###", CultureInfo.InvariantCulture)}");
            Add("M5 S0");
        }

        if (config.AirAssist) Add("M9");
        doc.SetCutAround(config, commands, poly, maxPwm);
    }

    public static List<(double X, double Y)> BuildPolygon(GCodeDocument doc, BoundingBox bounds, CutAroundConfig cfg)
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

        switch (cfg.Shape)
        {
            case CutAroundShape.RoundedRectangle:
                return BuildRoundedRect(minX, minY, w, h, Math.Min(cfg.CornerRadiusMm, Math.Min(w, h) * 0.48));

            case CutAroundShape.Circle:
            {
                var pts = doc.GetEngravingBurningPointsSample(12000);
                if (pts.Count >= 2)
                {
                    var (mecCx, mecCy, mecR) = ComputeMinimumEnclosingCircle(pts);
                    double r = Math.Max(0.1, mecR + m);
                    return BuildEllipse(mecCx, mecCy, r, r, 72);
                }
                double fallbackR = Math.Max(bounds.Width, bounds.Height) * 0.5 + m;
                return BuildEllipse(cx, cy, fallbackR, fallbackR, 72);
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
                return BuildEllipse(cx, cy, rx0 * maxNorm + m, ry0 * maxNorm + m, 72);
            }

            case CutAroundShape.Contour:
                return BuildClipperContour(doc, minX, minY, maxX, maxY, m);

            default:
                return new List<(double, double)> { (minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY) };
        }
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

    private static List<(double X, double Y)> BuildClipperContour(GCodeDocument doc, double fallbackMinX, double fallbackMinY, double fallbackMaxX, double fallbackMaxY, double marginMm)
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
            return fallbackRect;

        var bounds = doc.EngravingBounds.IsValid ? doc.EngravingBounds : doc.DrawingBounds;
        double maxDim = bounds.IsValid ? Math.Max(bounds.Width, bounds.Height) : 0;
        if (maxDim < 0.1)
            return fallbackRect;

        // 1. Rasterize engraving strokes onto an occupancy grid padded for morphological closing
        double cell = Math.Clamp(maxDim / 260.0, 0.15, 0.45);
        double closeMm = Math.Clamp(maxDim * 0.016, 0.85, 1.8);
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

        // 2. Morphological closing via exact 2-pass EDT: dilate -> fill interior holes -> erode (preserving original strokes)
        float closeCells = (float)(closeMm / cell);
        float closeThresh2 = closeCells * closeCells;
        var dist2Mask = ComputeSquaredEdt(mask, gridW, gridH);
        var dilated = new bool[gridW * gridH];
        for (int i = 0; i < dilated.Length; i++)
            dilated[i] = dist2Mask[i] <= closeThresh2;

        var exterior = MarkExterior4Connected(dilated, gridW, gridH);
        var dist2Outside = ComputeSquaredEdt(exterior, gridW, gridH);
        float erodeCells = Math.Max(0f, closeCells - 0.5f);
        float erodeThresh2 = erodeCells * erodeCells;

        var closed = new bool[gridW * gridH];
        for (int i = 0; i < closed.Length; i++)
            closed[i] = dist2Outside[i] >= erodeThresh2 || mask[i];

        var outerReachable = MarkExterior4Connected(closed, gridW, gridH);
        var finalMask = new bool[gridW * gridH];
        for (int i = 0; i < finalMask.Length; i++)
            finalMask[i] = !outerReachable[i];

        // 3. Bridge any disconnected 4-connected islands into one continuous sticker silhouette
        int bridgeRadius = Math.Max(1, (int)Math.Ceiling(0.6 / cell));
        if (BridgeDisconnectedComponents(finalMask, gridW, gridH, bridgeRadius))
        {
            var recheckOuter = MarkExterior4Connected(finalMask, gridW, gridH);
            for (int i = 0; i < finalMask.Length; i++)
                finalMask[i] = !recheckOuter[i];
        }

        // 4. Trace CCW outer boundary grid loop (uniform cell spacing)
        var contour = TraceOuterBoundary(finalMask, gridW, gridH, originX, originY, cell);
        if (contour.Count < 3)
        {
            var pts = doc.GetEngravingBurningPointsSample(12000);
            contour = pts.Count >= 3 ? FramingGenerator.ComputeConvexHull(pts) : fallbackRect;
        }

        // 5. Smooth grid stairsteps cleanly and simplify with closed RDP
        contour = SmoothClosedPolygon(contour, passes: 2);
        double rdpEps = Math.Clamp(maxDim * 0.004, 0.22, 0.55);
        contour = SimplifyClosedPolygonRdp(contour, rdpEps);

        if (contour.Count < 3)
            return fallbackRect;

        // 6. Normalize winding & apply outward die-cut margin via Clipper2
        var path = new Path64(contour.Select(p => new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale))));
        var paths = new Paths64 { path };

        Paths64 resultPaths = marginMm > 1e-4
            ? Clipper.InflatePaths(paths, marginMm * Scale, JoinType.Round, EndType.Polygon)
            : Clipper.Union(paths, FillRule.NonZero);

        if (resultPaths.Count == 0)
            return contour;

        var best = resultPaths.OrderByDescending(p => Math.Abs(Clipper.Area(p))).First();
        if (best.Count < 3)
            return contour;

        var simplified = Clipper.SimplifyPath(best, Math.Max(0.15, maxDim * 0.0025) * Scale, true);
        if (simplified.Count >= 3)
            best = simplified;

        return best.Select(pt => (pt.X / Scale, pt.Y / Scale)).ToList();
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

    private static List<(double X, double Y)> SmoothClosedPolygon(IReadOnlyList<(double X, double Y)> pts, int passes)
    {
        if (pts.Count < 4) return pts.ToList();
        var cur = pts.ToList();
        for (int p = 0; p < passes; p++)
        {
            int n = cur.Count;
            var next = new List<(double X, double Y)>(n);
            for (int i = 0; i < n; i++)
            {
                var prev = cur[(i - 1 + n) % n];
                var mid = cur[i];
                var nxt = cur[(i + 1) % n];
                next.Add((
                    0.25 * prev.X + 0.5 * mid.X + 0.25 * nxt.X,
                    0.25 * prev.Y + 0.5 * mid.Y + 0.25 * nxt.Y));
            }
            cur = next;
        }
        return cur;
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
