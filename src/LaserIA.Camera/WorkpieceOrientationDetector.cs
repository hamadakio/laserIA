using SkiaSharp;

namespace LaserIA.Camera;

public sealed record DetectedWorkpiece(
    double CenterXMm,
    double CenterYMm,
    double WidthMm,
    double HeightMm,
    double AngleDeg,
    double AreaMm2,
    double UpperZoneCenterXMm,
    double UpperZoneCenterYMm,
    double LowerZoneCenterXMm,
    double LowerZoneCenterYMm,
    List<(double X, double Y)> OrientedCornersMm);

public sealed record SemanticPlacementResult(
    bool Success,
    double TargetXMm,
    double TargetYMm,
    double RotateDeg,
    string Explanation);

public static class WorkpieceOrientationDetector
{
    public static DetectedWorkpiece? DetectPrimaryWorkpiece(
        byte[] rectifiedBedImageBytes,
        double bedWidthMm,
        double bedHeightMm,
        bool invertDarkMaterial = false)
    {
        using var bmp = SKBitmap.Decode(rectifiedBedImageBytes);
        if (bmp == null) return null;

        int maxDim = 200;
        int gw = Math.Min(bmp.Width, maxDim);
        int gh = Math.Max(1, (int)Math.Round(gw * (bmp.Height / (double)Math.Max(1, bmp.Width))));
        using var scaled = bmp.Resize(new SKImageInfo(gw, gh, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (scaled == null) return null;

        var pixels = scaled.Pixels;
        var gray = new byte[gw * gh];
        var hist = new int[256];
        for (int i = 0; i < gray.Length; i++)
        {
            var c = pixels[i];
            byte l = (byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000);
            gray[i] = l;
            hist[l]++;
        }

        int thresh = ComputeOtsuMidpoint(hist, gray.Length);
        var mask = new bool[gw * gh];
        for (int i = 0; i < gray.Length; i++)
            mask[i] = invertDarkMaterial ? gray[i] <= thresh : gray[i] > thresh;

        // Find largest connected component
        var visited = new bool[gw * gh];
        List<(double X, double Y)> bestPts = new();
        double mmPerPxX = bedWidthMm / gw;
        double mmPerPxY = bedHeightMm / gh;
        var q = new Queue<(int X, int Y)>();

        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                int idx = y * gw + x;
                if (!mask[idx] || visited[idx]) continue;
                visited[idx] = true;
                q.Enqueue((x, y));
                var comp = new List<(double X, double Y)>();
                while (q.Count > 0)
                {
                    var (cx, cy) = q.Dequeue();
                    comp.Add(((cx + 0.5) * mmPerPxX, (gh - 0.5 - cy) * mmPerPxY));
                    if (cx > 0 && mask[cy * gw + cx - 1] && !visited[cy * gw + cx - 1]) { visited[cy * gw + cx - 1] = true; q.Enqueue((cx - 1, cy)); }
                    if (cx + 1 < gw && mask[cy * gw + cx + 1] && !visited[cy * gw + cx + 1]) { visited[cy * gw + cx + 1] = true; q.Enqueue((cx + 1, cy)); }
                    if (cy > 0 && mask[(cy - 1) * gw + cx] && !visited[(cy - 1) * gw + cx]) { visited[(cy - 1) * gw + cx] = true; q.Enqueue((cx, cy - 1)); }
                    if (cy + 1 < gh && mask[(cy + 1) * gw + cx] && !visited[(cy + 1) * gw + cx]) { visited[(cy + 1) * gw + cx] = true; q.Enqueue((cx, cy + 1)); }
                }
                if (comp.Count > bestPts.Count) bestPts = comp;
            }
        }

        if (bestPts.Count < 20) return null;

        // 2D PCA covariance to extract exact principal axis angle
        double meanX = bestPts.Average(p => p.X);
        double meanY = bestPts.Average(p => p.Y);
        double cxx = 0, cyy = 0, cxy = 0;
        foreach (var p in bestPts)
        {
            double dx = p.X - meanX, dy = p.Y - meanY;
            cxx += dx * dx;
            cyy += dy * dy;
            cxy += dx * dy;
        }
        cxx /= bestPts.Count;
        cyy /= bestPts.Count;
        cxy /= bestPts.Count;

        double angleRad = 0.5 * Math.Atan2(2.0 * cxy, cxx - cyy);
        double cos = Math.Cos(angleRad), sin = Math.Sin(angleRad);

        double minU = double.MaxValue, maxU = double.MinValue;
        double minV = double.MaxValue, maxV = double.MinValue;
        foreach (var p in bestPts)
        {
            double dx = p.X - meanX, dy = p.Y - meanY;
            double u = dx * cos + dy * sin;
            double v = -dx * sin + dy * cos;
            if (u < minU) minU = u; if (u > maxU) maxU = u;
            if (v < minV) minV = v; if (v > maxV) maxV = v;
        }

        double obbW = maxU - minU;
        double obbH = maxV - minV;
        double obbMidU = (minU + maxU) * 0.5;
        double obbMidV = (minV + maxV) * 0.5;

        (double X, double Y) ToWorld(double u, double v) =>
            (Math.Round(meanX + u * cos - v * sin, 2), Math.Round(meanY + u * sin + v * cos, 2));

        var center = ToWorld(obbMidU, obbMidV);
        var upper = ToWorld(obbMidU, obbMidV + obbH * 0.25);
        var lower = ToWorld(obbMidU, obbMidV - obbH * 0.25);
        var corners = new List<(double X, double Y)>
        {
            ToWorld(minU, minV),
            ToWorld(maxU, minV),
            ToWorld(maxU, maxV),
            ToWorld(minU, maxV)
        };

        double angleDeg = Math.Round(angleRad * 180.0 / Math.PI, 2);
        // Normalize angle to [-90, 90]
        if (angleDeg > 90) angleDeg -= 180;
        if (angleDeg < -90) angleDeg += 180;

        double areaMm2 = Math.Round(bestPts.Count * mmPerPxX * mmPerPxY, 1);
        return new DetectedWorkpiece(center.X, center.Y, Math.Round(obbW, 2), Math.Round(obbH, 2), angleDeg, areaMm2, upper.X, upper.Y, lower.X, lower.Y, corners);
    }

    public static SemanticPlacementResult ComputeSemanticPlacement(
        DetectedWorkpiece wp,
        string instruction,
        double artWidthMm,
        double artHeightMm)
    {
        string low = (instruction ?? string.Empty).Trim().ToLowerInvariant();
        bool followTilt = low.Contains("inclina") || low.Contains("alinh") || low.Contains("ângulo") || low.Contains("angulo") || low.Contains("torta") || low.Contains("acompanh");
        bool upper = low.Contains("superior") || low.Contains("topo") || low.Contains("cima");
        bool lower = low.Contains("inferior") || low.Contains("baixo") || low.Contains("base");

        double cx = upper ? wp.UpperZoneCenterXMm : lower ? wp.LowerZoneCenterXMm : wp.CenterXMm;
        double cy = upper ? wp.UpperZoneCenterYMm : lower ? wp.LowerZoneCenterYMm : wp.CenterYMm;
        double rot = followTilt ? wp.AngleDeg : 0.0;

        double targetX = Math.Max(0.0, cx - artWidthMm * 0.5);
        double targetY = Math.Max(0.0, cy - artHeightMm * 0.5);
        string zoneLabel = upper ? "parte superior" : lower ? "parte inferior" : "centro";
        string exp = $"Posicionado na {zoneLabel} da peça em ({cx:0.1}, {cy:0.1}) mm{(followTilt ? $" acompanhando inclinação de {rot:0.1}°" : "")}.";

        return new(true, Math.Round(targetX, 2), Math.Round(targetY, 2), Math.Round(rot, 2), exp);
    }

    private static int ComputeOtsuMidpoint(int[] hist, int total)
    {
        double sum = 0;
        for (int t = 0; t < 256; t++) sum += t * hist[t];
        double sumB = 0;
        int wB = 0;
        double maxVar = -1;
        int bestFirst = 128, bestLast = 128;

        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            int wF = total - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            double mB = sumB / wB;
            double mF = (sum - sumB) / wF;
            double varBetween = (double)wB * wF * (mB - mF) * (mB - mF);
            if (varBetween > maxVar + 1e-6) { maxVar = varBetween; bestFirst = t; bestLast = t; }
            else if (Math.Abs(varBetween - maxVar) <= 1e-6) bestLast = t;
        }
        return Math.Clamp((bestFirst + bestLast) / 2, 20, 235);
    }
}
