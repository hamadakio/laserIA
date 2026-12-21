using SkiaSharp;

namespace LaserIA.Camera;

public sealed record ScrapRegion(
    int Id,
    double MinXMm,
    double MinYMm,
    double MaxXMm,
    double MaxYMm,
    double AreaMm2,
    double WidthMm,
    double HeightMm,
    double LargestInscribedRectXMm,
    double LargestInscribedRectYMm,
    double LargestInscribedRectWidthMm,
    double LargestInscribedRectHeightMm);

public sealed record ScrapPlacementSuggestion(
    bool Found,
    int ScrapRegionId,
    double PlaceXMm,
    double PlaceYMm,
    bool Rotated90,
    double MarginUsedMm,
    string Message);

public static class ScrapDetector
{
    public static List<ScrapRegion> DetectScrapRegions(
        byte[] rectifiedImageBytes,
        double bedWidthMm,
        double bedHeightMm,
        int brightnessThreshold = 0, // 0 = auto Otsu
        bool invertMaterialDark = false,
        double minAreaMm2 = 200.0)
    {
        using var bmp = SKBitmap.Decode(rectifiedImageBytes);
        if (bmp == null) return new();

        int maxDim = 200;
        int gw = Math.Min(bmp.Width, maxDim);
        int gh = Math.Max(1, (int)Math.Round(gw * (bmp.Height / (double)Math.Max(1, bmp.Width))));
        if (gh > maxDim) { gh = maxDim; gw = Math.Max(1, (int)Math.Round(gh * (bmp.Width / (double)Math.Max(1, bmp.Height)))); }

        using var scaled = bmp.Resize(new SKImageInfo(gw, gh, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (scaled == null) return new();

        var pixels = scaled.Pixels;
        var gray = new byte[gw * gh];
        var hist = new int[256];
        for (int i = 0; i < gray.Length; i++)
        {
            var c = pixels[i];
            byte luma = (byte)Math.Clamp((int)Math.Round(0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue), 0, 255);
            gray[i] = luma;
            hist[luma]++;
        }

        int thresh = brightnessThreshold > 0 ? Math.Clamp(brightnessThreshold, 10, 245) : ComputeOtsuThreshold(hist, gray.Length);
        var mask = new bool[gw * gh];
        for (int i = 0; i < gray.Length; i++)
            mask[i] = invertMaterialDark ? gray[i] <= thresh : gray[i] > thresh;

        // Connected component labeling (4-connected BFS) + largest inscribed free rectangle check
        var visited = new bool[gw * gh];
        var regions = new List<ScrapRegion>();
        double mmPerPxX = bedWidthMm / gw;
        double mmPerPxY = bedHeightMm / gh;
        double cellAreaMm2 = mmPerPxX * mmPerPxY;
        int regId = 1;

        var queue = new Queue<(int X, int Y)>();
        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                int idx = y * gw + x;
                if (!mask[idx] || visited[idx]) continue;

                visited[idx] = true;
                queue.Enqueue((x, y));
                int count = 0;
                int minX = x, maxX = x, minY = y, maxY = y;

                while (queue.Count > 0)
                {
                    var (cx, cy) = queue.Dequeue();
                    count++;
                    if (cx < minX) minX = cx; if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy; if (cy > maxY) maxY = cy;

                    if (cx > 0 && mask[cy * gw + cx - 1] && !visited[cy * gw + cx - 1]) { visited[cy * gw + cx - 1] = true; queue.Enqueue((cx - 1, cy)); }
                    if (cx + 1 < gw && mask[cy * gw + cx + 1] && !visited[cy * gw + cx + 1]) { visited[cy * gw + cx + 1] = true; queue.Enqueue((cx + 1, cy)); }
                    if (cy > 0 && mask[(cy - 1) * gw + cx] && !visited[(cy - 1) * gw + cx]) { visited[(cy - 1) * gw + cx] = true; queue.Enqueue((cx, cy - 1)); }
                    if (cy + 1 < gh && mask[(cy + 1) * gw + cx] && !visited[(cy + 1) * gw + cx]) { visited[(cy + 1) * gw + cx] = true; queue.Enqueue((cx, cy + 1)); }
                }

                double areaMm2 = count * cellAreaMm2;
                if (areaMm2 < minAreaMm2) continue;

                // Compute largest axis-aligned intact rectangle strictly inside this component (histogram DP)
                var (rx0, ry0, rw, rh) = FindLargestFreeRectInMask(mask, gw, gh, minX, minY, maxX, maxY);
                // Convert image top-down Y to bed bottom-up Y
                double bedMinX = minX * mmPerPxX;
                double bedMaxX = (maxX + 1) * mmPerPxX;
                double bedMinY = (gh - 1 - maxY) * mmPerPxY;
                double bedMaxY = (gh - minY) * mmPerPxY;

                double rectX = rx0 * mmPerPxX;
                double rectY = (gh - (ry0 + rh)) * mmPerPxY;
                double rectW = rw * mmPerPxX;
                double rectH = rh * mmPerPxY;

                if (rectW < 4.0 || rectH < 4.0) continue;

                regions.Add(new ScrapRegion(
                    regId++,
                    Math.Round(bedMinX, 2), Math.Round(bedMinY, 2),
                    Math.Round(bedMaxX, 2), Math.Round(bedMaxY, 2),
                    Math.Round(areaMm2, 1),
                    Math.Round(bedMaxX - bedMinX, 2), Math.Round(bedMaxY - bedMinY, 2),
                    Math.Round(rectX, 2), Math.Round(rectY, 2),
                    Math.Round(rectW, 2), Math.Round(rectH, 2)));
            }
        }

        return regions.OrderByDescending(r => r.LargestInscribedRectWidthMm * r.LargestInscribedRectHeightMm).ToList();
    }

    public static ScrapPlacementSuggestion FindBestPlacement(
        IReadOnlyList<ScrapRegion> regions,
        double partWidthMm,
        double partHeightMm,
        double marginMm = 3.0,
        bool allowRotate90 = true)
    {
        if (regions.Count == 0)
            return new(false, -1, 0, 0, false, marginMm, "Nenhuma área de material íntegro detectada pela câmera.");

        double reqW = partWidthMm + marginMm * 2.0;
        double reqH = partHeightMm + marginMm * 2.0;

        // Best-fit strategy: smallest scrap rectangle that fully holds the part + margin
        ScrapRegion? best = null;
        bool bestRot = false;
        double bestWaste = double.MaxValue;

        foreach (var r in regions)
        {
            double freeArea = r.LargestInscribedRectWidthMm * r.LargestInscribedRectHeightMm;
            if (r.LargestInscribedRectWidthMm >= reqW && r.LargestInscribedRectHeightMm >= reqH)
            {
                double waste = freeArea - (reqW * reqH);
                if (waste < bestWaste) { bestWaste = waste; best = r; bestRot = false; }
            }
            if (allowRotate90 && r.LargestInscribedRectWidthMm >= reqH && r.LargestInscribedRectHeightMm >= reqW)
            {
                double waste = freeArea - (reqW * reqH);
                if (waste < bestWaste) { bestWaste = waste; best = r; bestRot = true; }
            }
        }

        if (best == null)
            return new(false, -1, 0, 0, false, marginMm, $"Peça ({partWidthMm:0.#}x{partHeightMm:0.#}mm + margem {marginMm:0.#}mm) não coube em nenhum retalho detectado.");

        double px = best.LargestInscribedRectXMm + marginMm;
        double py = best.LargestInscribedRectYMm + marginMm;
        return new(
            true,
            best.Id,
            Math.Round(px, 2),
            Math.Round(py, 2),
            bestRot,
            marginMm,
            $"Melhor encaixe no retalho #{best.Id} em X={px:0.1}mm Y={py:0.1}mm{(bestRot ? " (rotacionado 90°)" : "")}.");
    }

    private static (int X, int Y, int W, int H) FindLargestFreeRectInMask(bool[] mask, int gw, int gh, int minX, int minY, int maxX, int maxY)
    {
        int w = maxX - minX + 1;
        var heights = new int[w];
        int bestArea = 0, bestX = minX, bestY = minY, bestW = 1, bestH = 1;

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = 0; x < w; x++)
                heights[x] = mask[y * gw + (minX + x)] ? heights[x] + 1 : 0;

            var stack = new Stack<int>();
            for (int i = 0; i <= w; i++)
            {
                int curH = i == w ? 0 : heights[i];
                while (stack.Count > 0 && heights[stack.Peek()] > curH)
                {
                    int h = heights[stack.Pop()];
                    int left = stack.Count == 0 ? 0 : stack.Peek() + 1;
                    int rectW = i - left;
                    int area = h * rectW;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        bestX = minX + left;
                        bestY = y - h + 1;
                        bestW = rectW;
                        bestH = h;
                    }
                }
                stack.Push(i);
            }
        }
        return (bestX, bestY, bestW, bestH);
    }

    private static int ComputeOtsuThreshold(int[] hist, int total)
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
            if (varBetween > maxVar + 1e-6)
            {
                maxVar = varBetween;
                bestFirst = t;
                bestLast = t;
            }
            else if (Math.Abs(varBetween - maxVar) <= 1e-6)
            {
                bestLast = t;
            }
        }
        return Math.Clamp((bestFirst + bestLast) / 2, 20, 235);
    }
}
