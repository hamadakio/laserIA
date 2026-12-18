using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace LaserIA.Cam.Raster;

public static class PotraceTracer
{
    public static List<List<(double X, double Y)>> TraceContours(Image<L8> gray, int threshold = 128, double simplifyEps = 0.6)
    {
        int w = gray.Width;
        int h = gray.Height;
        var mask = new bool[h, w];

        gray.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                    mask[y, x] = row[x].PackedValue < threshold;
            }
        });

        // Extract boundary grid edges (marching squares edge segments on pixel corners)
        var edges = new Dictionary<(int x, int y), List<(int x, int y)>>();
        void AddEdge((int x, int y) a, (int x, int y) b)
        {
            if (!edges.TryGetValue(a, out var list)) { list = new List<(int, int)>(2); edges[a] = list; }
            list.Add(b);
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!mask[y, x]) continue;
                // Top edge (x,y) -> (x+1,y)
                if (y == 0 || !mask[y - 1, x]) AddEdge((x, y), (x + 1, y));
                // Right edge (x+1,y) -> (x+1,y+1)
                if (x == w - 1 || !mask[y, x + 1]) AddEdge((x + 1, y), (x + 1, y + 1));
                // Bottom edge (x+1,y+1) -> (x,y+1)
                if (y == h - 1 || !mask[y + 1, x]) AddEdge((x + 1, y + 1), (x, y + 1));
                // Left edge (x,y+1) -> (x,y)
                if (x == 0 || !mask[y, x - 1]) AddEdge((x, y + 1), (x, y));
            }
        }

        var loops = new List<List<(double X, double Y)>>();
        while (edges.Count > 0)
        {
            var firstKey = edges.Keys.First();
            var poly = new List<(int x, int y)> { firstKey };
            var cur = firstKey;

            while (edges.TryGetValue(cur, out var nextList) && nextList.Count > 0)
            {
                var next = nextList[^1];
                nextList.RemoveAt(nextList.Count - 1);
                if (nextList.Count == 0) edges.Remove(cur);

                poly.Add(next);
                cur = next;
                if (cur == firstKey) break;
            }

            if (poly.Count >= 4)
            {
                var pts = poly.Select(p => ((double)p.x, (double)(h - p.y))).ToList();
                var simplified = DouglasPeucker(pts, simplifyEps);
                if (simplified.Count >= 3)
                    loops.Add(simplified);
            }
        }

        return loops;
    }

    public static List<(double X, double Y)> DouglasPeucker(IReadOnlyList<(double X, double Y)> points, double epsilon)
    {
        if (points.Count < 3 || epsilon <= 0)
            return points.ToList();

        double maxDist = 0;
        int index = 0;
        var a = points[0];
        var b = points[^1];

        for (int i = 1; i < points.Count - 1; i++)
        {
            double d = PerpDistance(points[i], a, b);
            if (d > maxDist)
            {
                maxDist = d;
                index = i;
            }
        }

        if (maxDist > epsilon)
        {
            var left = DouglasPeucker(points.Take(index + 1).ToList(), epsilon);
            var right = DouglasPeucker(points.Skip(index).ToList(), epsilon);
            left.RemoveAt(left.Count - 1);
            left.AddRange(right);
            return left;
        }

        return new List<(double X, double Y)> { a, b };
    }

    private static double PerpDistance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        return Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / Math.Sqrt(lenSq);
    }
}
