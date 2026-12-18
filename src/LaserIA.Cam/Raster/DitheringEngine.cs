using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace LaserIA.Cam.Raster;

public enum DitheringAlgorithm
{
    FloydSteinberg = 0,
    Atkinson = 1,
    Stucki = 2,
    JarvisJudiceNinke = 3,
    Burkes = 4,
    Sierra = 5,
    Bayer4x4 = 6
}

public static class DitheringEngine
{
    private static readonly int[,] Bayer4 =
    {
        {  0,  8,  2, 10 },
        { 12,  4, 14,  6 },
        {  3, 11,  1,  9 },
        { 15,  7, 13,  5 }
    };

    public static bool[,] Apply(Image<L8> grayImage, DitheringAlgorithm algorithm)
    {
        int w = grayImage.Width;
        int h = grayImage.Height;
        var result = new bool[h, w]; // true = burn (black)

        if (algorithm == DitheringAlgorithm.Bayer4x4)
        {
            grayImage.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < h; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < w; x++)
                    {
                        double threshold = ((Bayer4[y & 3, x & 3] + 0.5) / 16.0) * 255.0;
                        result[y, x] = row[x].PackedValue < threshold;
                    }
                }
            });
            return result;
        }

        var buf = new float[h, w];
        grayImage.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                    buf[y, x] = row[x].PackedValue;
            }
        });

        var (kernel, divisor) = GetErrorKernel(algorithm);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float oldVal = buf[y, x];
                float newVal = oldVal < 128f ? 0f : 255f;
                result[y, x] = newVal == 0f;
                float err = (oldVal - newVal) / divisor;

                foreach (var (dx, dy, weight) in kernel)
                {
                    int nx = x + dx;
                    int ny = y + dy;
                    if (nx >= 0 && nx < w && ny >= 0 && ny < h)
                        buf[ny, nx] += err * weight;
                }
            }
        }

        return result;
    }

    private static ((int dx, int dy, int w)[] Kernel, float Divisor) GetErrorKernel(DitheringAlgorithm algo) => algo switch
    {
        DitheringAlgorithm.Atkinson => (new[]
        {
            (1,0,1), (2,0,1), (-1,1,1), (0,1,1), (1,1,1), (0,2,1)
        }, 8f),

        DitheringAlgorithm.Stucki => (new[]
        {
            (1,0,8), (2,0,4),
            (-2,1,2), (-1,1,4), (0,1,8), (1,1,4), (2,1,2),
            (-2,2,1), (-1,2,2), (0,2,4), (1,2,2), (2,2,1)
        }, 42f),

        DitheringAlgorithm.JarvisJudiceNinke => (new[]
        {
            (1,0,7), (2,0,5),
            (-2,1,3), (-1,1,5), (0,1,7), (1,1,5), (2,1,3),
            (-2,2,1), (-1,2,3), (0,2,5), (1,2,3), (2,2,1)
        }, 48f),

        DitheringAlgorithm.Burkes => (new[]
        {
            (1,0,8), (2,0,4),
            (-2,1,2), (-1,1,4), (0,1,8), (1,1,4), (2,1,2)
        }, 32f),

        DitheringAlgorithm.Sierra => (new[]
        {
            (1,0,5), (2,0,3),
            (-2,1,2), (-1,1,4), (0,1,5), (1,1,4), (2,1,2),
            (-1,2,2), (0,2,3), (1,2,2)
        }, 32f),

        _ => (new[] // Floyd-Steinberg
        {
            (1,0,7), (-1,1,3), (0,1,5), (1,1,1)
        }, 16f)
    };
}
