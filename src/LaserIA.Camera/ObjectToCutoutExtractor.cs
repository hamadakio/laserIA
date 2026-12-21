using System.Globalization;
using System.Text;
using Clipper2Lib;
using SkiaSharp;

namespace LaserIA.Camera;

public sealed record ObjectCutoutResult(
    bool Success,
    List<(double X, double Y)> CutoutPolygonMm,
    double WidthMm,
    double HeightMm,
    double ClearanceMm,
    string CutGCode,
    string Summary);

public static class ObjectToCutoutExtractor
{
    private const double Scale = 1000.0;

    public static ObjectCutoutResult ExtractCutout(
        byte[] rectifiedBedImageBytes,
        double bedWidthMm,
        double bedHeightMm,
        double clearanceMm = 1.5,
        bool darkObjectOnLightBed = true,
        int cutSpeedMmMin = 240,
        int cutPowerPct = 95,
        int maxPwm = 1000)
    {
        using var bmp = SKBitmap.Decode(rectifiedBedImageBytes);
        if (bmp == null)
            return new(false, new(), 0, 0, clearanceMm, string.Empty, "Imagem da câmera inválida.");

        int maxDim = 200;
        int gw = Math.Min(bmp.Width, maxDim);
        int gh = Math.Max(1, (int)Math.Round(gw * (bmp.Height / (double)Math.Max(1, bmp.Width))));
        using var scaled = bmp.Resize(new SKImageInfo(gw, gh, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (scaled == null)
            return new(false, new(), 0, 0, clearanceMm, string.Empty, "Falha ao processar bitmap.");

        var pixels = scaled.Pixels;
        // Shadow-suppressed foreground mask: compare chromatic distance + strong luminance difference from border median
        var borderLumas = new List<double>();
        double br = 0, bg = 0, bb = 0; int bCount = 0;
        for (int x = 0; x < gw; x++)
        {
            AccumBorder(pixels[x]);
            AccumBorder(pixels[(gh - 1) * gw + x]);
        }
        void AccumBorder(SKColor c) { br += c.Red; bg += c.Green; bb += c.Blue; bCount++; borderLumas.Add((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000.0); }
        double bgR = br / bCount, bgG = bg / bCount, bgB = bb / bCount;
        double bgLuma = borderLumas.Average();

        var mask = new bool[gw * gh];
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            double luma = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000.0;
            double chromaDist = Math.Sqrt(Math.Pow(c.Red - bgR, 2) + Math.Pow(c.Green - bgG, 2) + Math.Pow(c.Blue - bgB, 2));
            bool strongDiff = darkObjectOnLightBed
                ? (bgLuma - luma > 55.0 || chromaDist > 68.0)
                : (luma - bgLuma > 55.0 || chromaDist > 68.0);
            mask[i] = strongDiff;
        }

        // Keep largest connected component
        var visited = new bool[gw * gh];
        var bestSet = new HashSet<(int X, int Y)>();
        var q = new Queue<(int X, int Y)>();
        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                int idx = y * gw + x;
                if (!mask[idx] || visited[idx]) continue;
                visited[idx] = true;
                q.Enqueue((x, y));
                var comp = new HashSet<(int X, int Y)>();
                while (q.Count > 0)
                {
                    var (cx, cy) = q.Dequeue();
                    comp.Add((cx, cy));
                    if (cx > 0 && mask[cy * gw + cx - 1] && !visited[cy * gw + cx - 1]) { visited[cy * gw + cx - 1] = true; q.Enqueue((cx - 1, cy)); }
                    if (cx + 1 < gw && mask[cy * gw + cx + 1] && !visited[cy * gw + cx + 1]) { visited[cy * gw + cx + 1] = true; q.Enqueue((cx + 1, cy)); }
                    if (cy > 0 && mask[(cy - 1) * gw + cx] && !visited[(cy - 1) * gw + cx]) { visited[(cy - 1) * gw + cx] = true; q.Enqueue((cx, cy - 1)); }
                    if (cy + 1 < gh && mask[(cy + 1) * gw + cx] && !visited[(cy + 1) * gw + cx]) { visited[(cy + 1) * gw + cx] = true; q.Enqueue((cx, cy + 1)); }
                }
                if (comp.Count > bestSet.Count) bestSet = comp;
            }
        }

        if (bestSet.Count < 15)
            return new(false, new(), 0, 0, clearanceMm, string.Empty, "Nenhum objeto físico destacado encontrado na mesa.");

        // Build convex/concise hull polygon from boundary pixels mapped to bed mm coordinates
        double mmPerPxX = bedWidthMm / gw;
        double mmPerPxY = bedHeightMm / gh;
        var edgePts = new List<(double X, double Y)>();
        foreach (var (x, y) in bestSet)
        {
            bool isEdge = !bestSet.Contains((x - 1, y)) || !bestSet.Contains((x + 1, y)) ||
                          !bestSet.Contains((x, y - 1)) || !bestSet.Contains((x, y + 1));
            if (isEdge)
                edgePts.Add(((x + 0.5) * mmPerPxX, (gh - 0.5 - y) * mmPerPxY));
        }

        var hull = ComputeConvexHull(edgePts);
        if (hull.Count < 3)
            return new(false, new(), 0, 0, clearanceMm, string.Empty, "Não foi possível fechar o contorno do objeto.");

        // Apply exact outward clearance offset via Clipper2
        var path64 = new Path64(hull.Select(p => new Point64((long)Math.Round(p.X * Scale), (long)Math.Round(p.Y * Scale))));
        if (Clipper.Area(path64) < 0) path64.Reverse();
        double clear = Math.Clamp(clearanceMm, 0.0, 20.0);
        var inflated = clear > 0.05
            ? Clipper.InflatePaths(new Paths64 { path64 }, clear * Scale, JoinType.Round, EndType.Polygon)
            : new Paths64 { path64 };
        var finalPath = inflated.Count > 0 ? inflated.OrderByDescending(p => Math.Abs(Clipper.Area(p))).First() : path64;
        var polyMm = finalPath.Select(pt => (Math.Round(pt.X / Scale, 3), Math.Round(pt.Y / Scale, 3))).ToList();

        double wMm = polyMm.Max(p => p.Item1) - polyMm.Min(p => p.Item1);
        double hMm = polyMm.Max(p => p.Item2) - polyMm.Min(p => p.Item2);
        int sVal = (int)Math.Round((Math.Clamp(cutPowerPct, 1, 100) / 100.0) * Math.Max(1, maxPwm));

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "; === LaserIA Object-to-Cutout (folga {0:0.##}mm | {1:0.#}x{2:0.#}mm) ===", clear, wMm, hMm));
        sb.AppendLine("G90\nG21\nM5 S0\nM8");
        sb.AppendLine($"F{Math.Clamp(cutSpeedMmMin, 20, 15000)}");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", polyMm[0].Item1, polyMm[0].Item2));
        sb.AppendLine($"M3 S{sVal}");
        for (int i = 1; i < polyMm.Count; i++)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", polyMm[i].Item1, polyMm[i].Item2));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", polyMm[0].Item1, polyMm[0].Item2));
        sb.AppendLine("M5 S0\nM9");

        return new(true, polyMm, Math.Round(wMm, 2), Math.Round(hMm, 2), clear, sb.ToString(),
            $"Berço sob medida extraído: {wMm:0.1}×{hMm:0.1} mm (folga {clear:0.##} mm, {polyMm.Count} vértices).");
    }

    private static List<(double X, double Y)> ComputeConvexHull(List<(double X, double Y)> pts)
    {
        var s = pts.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (s.Count <= 2) return s;
        static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var lo = new List<(double X, double Y)>();
        foreach (var p in s) { while (lo.Count >= 2 && Cross(lo[^2], lo[^1], p) <= 0) lo.RemoveAt(lo.Count - 1); lo.Add(p); }
        var hi = new List<(double X, double Y)>();
        for (int i = s.Count - 1; i >= 0; i--) { var p = s[i]; while (hi.Count >= 2 && Cross(hi[^2], hi[^1], p) <= 0) hi.RemoveAt(hi.Count - 1); hi.Add(p); }
        lo.RemoveAt(lo.Count - 1); hi.RemoveAt(hi.Count - 1); lo.AddRange(hi);
        return lo;
    }
}
