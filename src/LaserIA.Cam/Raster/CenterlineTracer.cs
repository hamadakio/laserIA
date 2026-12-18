using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace LaserIA.Cam.Raster;

public static class CenterlineTracer
{
    public static List<List<(double X, double Y)>> TraceCenterlines(Image<L8> gray, int threshold = 128)
    {
        int w = gray.Width;
        int h = gray.Height;
        var img = new bool[h, w];

        gray.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                    img[y, x] = row[x].PackedValue < threshold;
            }
        });

        // Zhang-Suen morphological thinning
        bool changed;
        int iter = 0;
        do
        {
            changed = false;
            var toRemove = new List<(int y, int x)>();

            for (int step = 0; step < 2; step++)
            {
                toRemove.Clear();
                for (int y = 1; y < h - 1; y++)
                {
                    for (int x = 1; x < w - 1; x++)
                    {
                        if (!img[y, x]) continue;
                        bool p2 = img[y - 1, x], p3 = img[y - 1, x + 1], p4 = img[y, x + 1], p5 = img[y + 1, x + 1];
                        bool p6 = img[y + 1, x], p7 = img[y + 1, x - 1], p8 = img[y, x - 1], p9 = img[y - 1, x - 1];

                        int n = (p2 ? 1 : 0) + (p3 ? 1 : 0) + (p4 ? 1 : 0) + (p5 ? 1 : 0) +
                                (p6 ? 1 : 0) + (p7 ? 1 : 0) + (p8 ? 1 : 0) + (p9 ? 1 : 0);
                        if (n is < 2 or > 6) continue;

                        int a = (!p2 && p3 ? 1 : 0) + (!p3 && p4 ? 1 : 0) + (!p4 && p5 ? 1 : 0) + (!p5 && p6 ? 1 : 0) +
                                (!p6 && p7 ? 1 : 0) + (!p7 && p8 ? 1 : 0) + (!p8 && p9 ? 1 : 0) + (!p9 && p2 ? 1 : 0);
                        if (a != 1) continue;

                        bool c1 = step == 0 ? (!p2 || !p4 || !p6) : (!p2 || !p4 || !p8);
                        bool c2 = step == 0 ? (!p4 || !p6 || !p8) : (!p2 || !p6 || !p8);
                        if (c1 && c2)
                            toRemove.Add((y, x));
                    }
                }

                if (toRemove.Count > 0)
                {
                    changed = true;
                    foreach (var (ry, rx) in toRemove)
                        img[ry, rx] = false;
                }
            }
            iter++;
        } while (changed && iter < 80);

        // Extract connected polylines from skeleton pixels
        var visited = new bool[h, w];
        var chains = new List<List<(double X, double Y)>>();
        int[] dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
        int[] dy8 = { 0, 1, 1, 1, 0, -1, -1, -1 };

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!img[y, x] || visited[y, x]) continue;

                var chain = new List<(double X, double Y)>();
                int cx = x, cy = y;
                while (true)
                {
                    visited[cy, cx] = true;
                    chain.Add((cx + 0.5, h - (cy + 0.5)));

                    int nx = -1, ny = -1;
                    for (int d = 0; d < 8; d++)
                    {
                        int tx = cx + dx8[d], ty = cy + dy8[d];
                        if (tx >= 0 && tx < w && ty >= 0 && ty < h && img[ty, tx] && !visited[ty, tx])
                        {
                            nx = tx; ny = ty; break;
                        }
                    }
                    if (nx < 0) break;
                    cx = nx; cy = ny;
                }

                if (chain.Count >= 2)
                    chains.Add(PotraceTracer.DouglasPeucker(chain, 0.5));
            }
        }

        if (chains.Count == 0)
            return PotraceTracer.TraceContours(gray, threshold, 0.8);

        return chains;
    }
}
