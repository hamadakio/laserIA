using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace LaserIA.Cam.Raster;

public sealed class PhotoStudioOptions
{
    public int Brightness { get; set; } = 100;     // 0..200 (100 = neutral)
    public int Contrast { get; set; } = 100;       // 0..200 (100 = neutral)
    public double Gamma { get; set; } = 1.0;       // 0.2..3.0
    public int WhiteClip { get; set; } = 248;      // 180..255
    public double SharpenAmount { get; set; } = 0; // 0..3
    public bool Invert { get; set; } = false;
    public bool AutoEnhance { get; set; } = false;
    public bool CircleMask { get; set; } = false;
    public bool AutoTrimMargins { get; set; } = true;
    public int RotateDegrees { get; set; } = 0;    // 0, 90, 180, 270
    public bool FlipHorizontal { get; set; } = false;
    public bool FlipVertical { get; set; } = false;

    public PhotoStudioOptions Clone() => (PhotoStudioOptions)MemberwiseClone();

    public void ValidateAndClamp()
    {
        Brightness = Math.Clamp(Brightness, 0, 200);
        Contrast = Math.Clamp(Contrast, 0, 200);
        Gamma = Math.Clamp(Gamma, 0.2, 3.0);
        WhiteClip = Math.Clamp(WhiteClip, 150, 255);
        SharpenAmount = Math.Clamp(SharpenAmount, 0.0, 3.0);
        RotateDegrees = ((RotateDegrees % 360) + 360) % 360;
    }
}

public static class PhotoStudioProcessor
{
    public static (int Width, int Height) GetImageDimensions(byte[] imageBytes)
    {
        var info = Image.Identify(imageBytes);
        return (info.Width, info.Height);
    }

    public static byte[] CreateVisionThumbnailJpeg(byte[] imageBytes, int maxDimensionPx = 768)
    {
        using var img = Image.Load<Rgba32>(imageBytes);
        if (img.Width > maxDimensionPx || img.Height > maxDimensionPx)
        {
            double ratio = Math.Min(maxDimensionPx / (double)img.Width, maxDimensionPx / (double)img.Height);
            int nw = Math.Max(1, (int)Math.Round(img.Width * ratio));
            int nh = Math.Max(1, (int)Math.Round(img.Height * ratio));
            img.Mutate(x => x.Resize(nw, nh));
        }

        // Flatten alpha over white background for clean laser vision analysis
        using var flattened = new Image<Rgb24>(img.Width, img.Height, Color.White);
        flattened.Mutate(x => x.DrawImage(img, 1f));
        using var ms = new MemoryStream();
        flattened.SaveAsJpeg(ms);
        return ms.ToArray();
    }

    public static byte[] ProcessToPreviewPng(byte[] sourceBytes, PhotoStudioOptions opts)
    {
        using var gray = ProcessToGrayscale(sourceBytes, opts, 600);
        using var ms = new MemoryStream();
        gray.SaveAsPng(ms);
        return ms.ToArray();
    }

    public static Image<L8> ProcessToGrayscale(byte[] sourceBytes, PhotoStudioOptions opts, int? maxPreviewWidth = null)
    {
        opts.ValidateAndClamp();
        using var rgba = Image.Load<Rgba32>(sourceBytes);

        rgba.Mutate(ctx =>
        {
            if (opts.RotateDegrees is 90 or 180 or 270)
                ctx.Rotate(opts.RotateDegrees);
            if (opts.FlipHorizontal)
                ctx.Flip(FlipMode.Horizontal);
            if (opts.FlipVertical)
                ctx.Flip(FlipMode.Vertical);

            if (maxPreviewWidth.HasValue && rgba.Width > maxPreviewWidth.Value)
            {
                int nh = Math.Max(1, (int)Math.Round(rgba.Height * (maxPreviewWidth.Value / (double)rgba.Width)));
                ctx.Resize(maxPreviewWidth.Value, nh);
            }

            if (opts.SharpenAmount > 0.05)
                ctx.GaussianSharpen((float)opts.SharpenAmount);
        });

        var gray = new Image<L8>(rgba.Width, rgba.Height);
        int w = rgba.Width;
        int h = rgba.Height;

        // First pass: weighted luminance with alpha compositing over white
        int minL = 255, maxL = 0;
        rgba.ProcessPixelRows(gray, (srcAccessor, dstAccessor) =>
        {
            for (int y = 0; y < h; y++)
            {
                var srcRow = srcAccessor.GetRowSpan(y);
                var dstRow = dstAccessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    var p = srcRow[x];
                    double a = p.A / 255.0;
                    double r = p.R * a + 255.0 * (1.0 - a);
                    double g = p.G * a + 255.0 * (1.0 - a);
                    double b = p.B * a + 255.0 * (1.0 - a);
                    byte lum = (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
                    dstRow[x] = new L8(lum);
                    if (lum < minL) minL = lum;
                    if (lum > maxL) maxL = lum;
                }
            }
        });

        double bOffset = (opts.Brightness - 100) * 1.28;
        double cFactor = opts.Contrast / 100.0;
        cFactor *= cFactor;
        double invGamma = 1.0 / opts.Gamma;
        bool stretch = opts.AutoEnhance && maxL > minL + 8;

        double cx = (w - 1) * 0.5;
        double cy = (h - 1) * 0.5;
        double radSq = Math.Pow(Math.Min(w, h) * 0.5, 2);

        gray.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    if (opts.CircleMask)
                    {
                        double dx = x - cx, dy = y - cy;
                        if (dx * dx + dy * dy > radSq)
                        {
                            row[x] = new L8(255);
                            continue;
                        }
                    }

                    double v = row[x].PackedValue;
                    if (stretch)
                        v = (v - minL) * 255.0 / (maxL - minL);

                    v = ((v / 255.0 - 0.5) * cFactor + 0.5) * 255.0 + bOffset;
                    v = Math.Clamp(v, 0.0, 255.0);
                    v = Math.Pow(v / 255.0, invGamma) * 255.0;

                    if (opts.Invert)
                        v = 255.0 - v;

                    if (v >= opts.WhiteClip)
                        v = 255.0;

                    row[x] = new L8((byte)Math.Clamp((int)Math.Round(v), 0, 255));
                }
            }
        });

        // Trim empty white margins so physical mm/cm dimensions match the actual engraved artwork
        if (opts.AutoTrimMargins && !opts.CircleMask && !opts.Invert && w > 4 && h > 4)
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            const byte contentThreshold = 250;
            gray.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < h; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < w; x++)
                    {
                        if (row[x].PackedValue < contentThreshold)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
            });

            if (maxX >= minX && maxY >= minY)
            {
                int cropW = maxX - minX + 1;
                int cropH = maxY - minY + 1;
                if (cropW >= 2 && cropH >= 2 && (cropW < w || cropH < h))
                {
                    gray.Mutate(ctx => ctx.Crop(new Rectangle(minX, minY, cropW, cropH)));
                }
            }
        }

        return gray;
    }
}
