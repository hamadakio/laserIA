using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace LaserIA.Camera;

public static class PerspectiveCalibrator
{
    /// <summary>
    /// Computes the 3x3 homography matrix mapping (x, y) in dst space to (u, v) in src space.
    /// srcPtsNorm: 4 normalized points (0..1) corresponding to [BottomLeft, BottomRight, TopRight, TopLeft] of the laser bed.
    /// </summary>
    public static double[,] ComputeHomography(
        (double X, double Y)[] dstPts,
        (double X, double Y)[] srcPts)
    {
        if (dstPts.Length != 4 || srcPts.Length != 4)
            throw new ArgumentException("São necessários exatamente 4 pares de pontos.");

        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            double x = dstPts[i].X, y = dstPts[i].Y;
            double u = srcPts[i].X, v = srcPts[i].Y;

            int r1 = 2 * i;
            a[r1, 0] = x; a[r1, 1] = y; a[r1, 2] = 1;
            a[r1, 6] = -u * x; a[r1, 7] = -u * y; a[r1, 8] = u;

            int r2 = 2 * i + 1;
            a[r2, 3] = x; a[r2, 4] = y; a[r2, 5] = 1;
            a[r2, 6] = -v * x; a[r2, 7] = -v * y; a[r2, 8] = v;
        }

        // Gaussian elimination with partial pivoting
        for (int col = 0; col < 8; col++)
        {
            int pivot = col;
            double maxVal = Math.Abs(a[col, col]);
            for (int r = col + 1; r < 8; r++)
            {
                double val = Math.Abs(a[r, col]);
                if (val > maxVal) { maxVal = val; pivot = r; }
            }

            if (maxVal < 1e-12)
                throw new InvalidOperationException("Pontos colineares ou inválidos para calibração de perspectiva.");

            if (pivot != col)
            {
                for (int c = col; c < 9; c++)
                    (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
            }

            double div = a[col, col];
            for (int c = col; c < 9; c++) a[col, c] /= div;

            for (int r = 0; r < 8; r++)
            {
                if (r == col) continue;
                double factor = a[r, col];
                for (int c = col; c < 9; c++)
                    a[r, c] -= factor * a[col, c];
            }
        }

        return new double[,]
        {
            { a[0, 8], a[1, 8], a[2, 8] },
            { a[3, 8], a[4, 8], a[5, 8] },
            { a[6, 8], a[7, 8], 1.0 }
        };
    }

    public static (double X, double Y) ApplyHomography(double[,] h, double x, double y)
    {
        double w = h[2, 0] * x + h[2, 1] * y + h[2, 2];
        if (Math.Abs(w) < 1e-9) w = 1e-9;
        return ((h[0, 0] * x + h[0, 1] * y + h[0, 2]) / w,
                (h[1, 0] * x + h[1, 1] * y + h[1, 2]) / w);
    }

    public static byte[] WarpToRectifiedBedJpeg(
        byte[] rawJpegBytes,
        double[] sourcePointsNorm,
        double bedWidthMm,
        double bedHeightMm,
        int outputWidthPx = 900)
    {
        if (sourcePointsNorm.Length != 8)
            throw new ArgumentException("sourcePointsNorm deve ter 8 valores (4 pontos x,y).");

        using var src = Image.Load<Rgb24>(rawJpegBytes);
        int sw = src.Width;
        int sh = src.Height;

        int outW = Math.Clamp(outputWidthPx, 200, 1600);
        int outH = Math.Clamp((int)Math.Round(outW * (bedHeightMm / Math.Max(1.0, bedWidthMm))), 200, 1600);

        // Destination corners in rectified image (Y-down):
        // [0] BottomLeft -> (0, outH-1)
        // [1] BottomRight -> (outW-1, outH-1)
        // [2] TopRight -> (outW-1, 0)
        // [3] TopLeft -> (0, 0)
        var dstPts = new[]
        {
            (0.0, (double)(outH - 1)),
            ((double)(outW - 1), (double)(outH - 1)),
            ((double)(outW - 1), 0.0),
            (0.0, 0.0)
        };

        var srcPts = new[]
        {
            (sourcePointsNorm[0] * (sw - 1), sourcePointsNorm[1] * (sh - 1)),
            (sourcePointsNorm[2] * (sw - 1), sourcePointsNorm[3] * (sh - 1)),
            (sourcePointsNorm[4] * (sw - 1), sourcePointsNorm[5] * (sh - 1)),
            (sourcePointsNorm[6] * (sw - 1), sourcePointsNorm[7] * (sh - 1))
        };

        var h = ComputeHomography(dstPts, srcPts);

        var srcPixels = new Rgb24[sh, sw];
        src.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < sh; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < sw; x++)
                    srcPixels[y, x] = row[x];
            }
        });

        using var dst = new Image<Rgb24>(outW, outH);
        dst.ProcessPixelRows(acc =>
        {
            for (int dy = 0; dy < outH; dy++)
            {
                var row = acc.GetRowSpan(dy);
                for (int dx = 0; dx < outW; dx++)
                {
                    var (sx, sy) = ApplyHomography(h, dx, dy);
                    if (sx >= 0 && sx < sw - 1 && sy >= 0 && sy < sh - 1)
                    {
                        int x0 = (int)sx, y0 = (int)sy;
                        double fx = sx - x0, fy = sy - y0;
                        var c00 = srcPixels[y0, x0];
                        var c10 = srcPixels[y0, x0 + 1];
                        var c01 = srcPixels[y0 + 1, x0];
                        var c11 = srcPixels[y0 + 1, x0 + 1];

                        byte r = Bilerp(c00.R, c10.R, c01.R, c11.R, fx, fy);
                        byte g = Bilerp(c00.G, c10.G, c01.G, c11.G, fx, fy);
                        byte b = Bilerp(c00.B, c10.B, c01.B, c11.B, fx, fy);
                        row[dx] = new Rgb24(r, g, b);
                    }
                    else
                    {
                        row[dx] = new Rgb24(15, 23, 42);
                    }
                }
            }
        });

        using var ms = new MemoryStream();
        dst.SaveAsJpeg(ms);
        return ms.ToArray();
    }

    private static byte Bilerp(byte c00, byte c10, byte c01, byte c11, double fx, double fy)
    {
        double top = c00 + (c10 - c00) * fx;
        double bot = c01 + (c11 - c01) * fx;
        return (byte)Math.Clamp((int)Math.Round(top + (bot - top) * fy), 0, 255);
    }
}
