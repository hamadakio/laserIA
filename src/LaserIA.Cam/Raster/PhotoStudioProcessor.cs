using SkiaSharp;

namespace LaserIA.Cam.Raster;

public sealed class GrayscaleImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; } // row-major: y * Width + x

    public GrayscaleImage(int width, int height, byte[]? pixels = null)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Pixels = pixels ?? new byte[Width * Height];
    }

    public byte this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    public GrayscaleImage Resize(int newWidth, int newHeight)
    {
        newWidth = Math.Max(1, newWidth);
        newHeight = Math.Max(1, newHeight);
        if (newWidth == Width && newHeight == Height)
            return new GrayscaleImage(Width, Height, (byte[])Pixels.Clone());

        using var srcBmp = ToSkBitmap();
        using var dstBmp = new SKBitmap(newWidth, newHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(dstBmp))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(srcBmp);
            canvas.DrawImage(img, new SKRect(0, 0, newWidth, newHeight), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }

        var dstPixels = new byte[newWidth * newHeight];
        var colors = dstBmp.Pixels;
        for (int i = 0; i < dstPixels.Length; i++)
        {
            var c = colors[i];
            dstPixels[i] = (byte)Math.Clamp((int)Math.Round(0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue), 0, 255);
        }
        return new GrayscaleImage(newWidth, newHeight, dstPixels);
    }

    public GrayscaleImage Crop(int minX, int minY, int cropW, int cropH)
    {
        cropW = Math.Clamp(cropW, 1, Width - minX);
        cropH = Math.Clamp(cropH, 1, Height - minY);
        var cropped = new byte[cropW * cropH];
        for (int y = 0; y < cropH; y++)
            Array.Copy(Pixels, (minY + y) * Width + minX, cropped, y * cropW, cropW);
        return new GrayscaleImage(cropW, cropH, cropped);
    }

    public SKBitmap ToSkBitmap()
    {
        var bmp = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var colors = new SKColor[Width * Height];
        for (int i = 0; i < colors.Length; i++)
        {
            byte v = Pixels[i];
            colors[i] = new SKColor(v, v, v, 255);
        }
        bmp.Pixels = colors;
        return bmp;
    }

    public byte[] EncodePng()
    {
        using var bmp = ToSkBitmap();
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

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
    public bool RemoveBackground { get; set; } = false;
    public int BackgroundTolerance { get; set; } = 28; // 5..100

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
        using var ms = new MemoryStream(imageBytes);
        using var codec = SKCodec.Create(ms);
        if (codec != null)
            return (codec.Info.Width, codec.Info.Height);

        var info = SKBitmap.DecodeBounds(imageBytes);
        return (info.Width, info.Height);
    }

    public static byte[] CreateVisionThumbnailJpeg(byte[] imageBytes, int maxDimensionPx = 768)
    {
        using var src = SKBitmap.Decode(imageBytes) ?? throw new InvalidOperationException("Não foi possível decodificar a imagem.");
        int nw = src.Width;
        int nh = src.Height;
        if (nw > maxDimensionPx || nh > maxDimensionPx)
        {
            double ratio = Math.Min(maxDimensionPx / (double)nw, maxDimensionPx / (double)nh);
            nw = Math.Max(1, (int)Math.Round(nw * ratio));
            nh = Math.Max(1, (int)Math.Round(nh * ratio));
        }

        using var flattened = new SKBitmap(nw, nh, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(flattened))
        {
            canvas.Clear(SKColors.White);
            using var img = SKImage.FromBitmap(src);
            canvas.DrawImage(img, new SKRect(0, 0, nw, nh), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }

        using var outImg = SKImage.FromBitmap(flattened);
        using var data = outImg.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    public static byte[] ProcessToPreviewPng(byte[] sourceBytes, PhotoStudioOptions opts) =>
        ProcessToGrayscale(sourceBytes, opts, 600).EncodePng();

    public static GrayscaleImage ProcessToGrayscale(byte[] sourceBytes, PhotoStudioOptions opts, int? maxPreviewWidth = null)
    {
        opts.ValidateAndClamp();
        using var raw = SKBitmap.Decode(sourceBytes) ?? throw new InvalidOperationException("Não foi possível decodificar a imagem.");

        // Compute rotated dimensions
        int rot = opts.RotateDegrees is 90 or 180 or 270 ? opts.RotateDegrees : 0;
        int tw = rot is 90 or 270 ? raw.Height : raw.Width;
        int th = rot is 90 or 270 ? raw.Width : raw.Height;

        if (maxPreviewWidth.HasValue && tw > maxPreviewWidth.Value)
        {
            double s = maxPreviewWidth.Value / (double)tw;
            tw = Math.Max(1, maxPreviewWidth.Value);
            th = Math.Max(1, (int)Math.Round(th * s));
        }

        using var transformed = new SKBitmap(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(transformed))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(tw * 0.5f, th * 0.5f);
            if (opts.FlipHorizontal || opts.FlipVertical)
                canvas.Scale(opts.FlipHorizontal ? -1f : 1f, opts.FlipVertical ? -1f : 1f);
            if (rot != 0)
                canvas.RotateDegrees(rot);

            float drawW = rot is 90 or 270 ? th : tw;
            float drawH = rot is 90 or 270 ? tw : th;
            using var img = SKImage.FromBitmap(raw);
            canvas.DrawImage(img, new SKRect(-drawW * 0.5f, -drawH * 0.5f, drawW * 0.5f, drawH * 0.5f),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }

        int w = transformed.Width;
        int h = transformed.Height;
        var srcColors = transformed.Pixels;
        if (opts.RemoveBackground && w > 2 && h > 2)
        {
            srcColors = RemoveUniformBorderBackground(srcColors, w, h, Math.Clamp(opts.BackgroundTolerance, 5, 100));
        }
        var grayPixels = new byte[w * h];

        int minL = 255, maxL = 0;
        for (int i = 0; i < srcColors.Length; i++)
        {
            var p = srcColors[i];
            double a = p.Alpha / 255.0;
            // SKColor is premultiplied when AlphaType.Premul; unpremultiply over white safely
            double r = p.Red + 255.0 * (1.0 - a);
            double g = p.Green + 255.0 * (1.0 - a);
            double b = p.Blue + 255.0 * (1.0 - a);
            byte lum = (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);
            grayPixels[i] = lum;
            if (lum < minL) minL = lum;
            if (lum > maxL) maxL = lum;
        }

        if (opts.SharpenAmount > 0.05 && w > 2 && h > 2)
        {
            var sharpened = (byte[])grayPixels.Clone();
            double amt = opts.SharpenAmount * 0.6;
            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int idx = y * w + x;
                    double center = grayPixels[idx];
                    double neighbors = (grayPixels[idx - 1] + grayPixels[idx + 1] + grayPixels[idx - w] + grayPixels[idx + w]) * 0.25;
                    sharpened[idx] = (byte)Math.Clamp((int)Math.Round(center + (center - neighbors) * amt), 0, 255);
                }
            }
            grayPixels = sharpened;
        }

        double bOffset = (opts.Brightness - 100) * 1.28;
        double cFactor = opts.Contrast / 100.0;
        cFactor *= cFactor;
        double invGamma = 1.0 / opts.Gamma;
        bool stretch = opts.AutoEnhance && maxL > minL + 8;

        double cx = (w - 1) * 0.5;
        double cy = (h - 1) * 0.5;
        double radSq = Math.Pow(Math.Min(w, h) * 0.5, 2);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (opts.CircleMask)
                {
                    double dx = x - cx, dy = y - cy;
                    if (dx * dx + dy * dy > radSq)
                    {
                        grayPixels[idx] = 255;
                        continue;
                    }
                }

                double v = grayPixels[idx];
                if (stretch)
                    v = (v - minL) * 255.0 / (maxL - minL);

                v = ((v / 255.0 - 0.5) * cFactor + 0.5) * 255.0 + bOffset;
                v = Math.Clamp(v, 0.0, 255.0);
                v = Math.Pow(v / 255.0, invGamma) * 255.0;

                if (opts.Invert)
                    v = 255.0 - v;

                if (v >= opts.WhiteClip)
                    v = 255.0;

                grayPixels[idx] = (byte)Math.Clamp((int)Math.Round(v), 0, 255);
            }
        }

        var result = new GrayscaleImage(w, h, grayPixels);

        if (opts.AutoTrimMargins && !opts.CircleMask && !opts.Invert && w > 4 && h > 4)
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            const byte contentThreshold = 250;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (grayPixels[y * w + x] < contentThreshold)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX >= minX && maxY >= minY)
            {
                int cropW = maxX - minX + 1;
                int cropH = maxY - minY + 1;
                if (cropW >= 2 && cropH >= 2 && (cropW < w || cropH < h))
                    return result.Crop(minX, minY, cropW, cropH);
            }
        }

        return result;
    }

    private static SKColor[] RemoveUniformBorderBackground(SKColor[] pixels, int w, int h, int tolerance)
    {
        var copy = (SKColor[])pixels.Clone();
        // Sample average color from the 4 image corners
        var corners = new[] { copy[0], copy[w - 1], copy[(h - 1) * w], copy[h * w - 1] };
        int bgR = (int)corners.Average(c => c.Red);
        int bgG = (int)corners.Average(c => c.Green);
        int bgB = (int)corners.Average(c => c.Blue);
        int tolSq = tolerance * tolerance * 3;

        var visited = new bool[w * h];
        var q = new Queue<(int X, int Y)>();

        void TrySeed(int x, int y)
        {
            int idx = y * w + x;
            if (visited[idx]) return;
            var c = copy[idx];
            int dr = c.Red - bgR, dg = c.Green - bgG, db = c.Blue - bgB;
            if (dr * dr + dg * dg + db * db <= tolSq)
            {
                visited[idx] = true;
                q.Enqueue((x, y));
            }
        }

        for (int x = 0; x < w; x++) { TrySeed(x, 0); TrySeed(x, h - 1); }
        for (int y = 0; y < h; y++) { TrySeed(0, y); TrySeed(w - 1, y); }

        while (q.Count > 0)
        {
            var (cx, cy) = q.Dequeue();
            copy[cy * w + cx] = SKColors.White;
            if (cx > 0) TrySeed(cx - 1, cy);
            if (cx + 1 < w) TrySeed(cx + 1, cy);
            if (cy > 0) TrySeed(cx, cy - 1);
            if (cy + 1 < h) TrySeed(cx, cy + 1);
        }

        return copy;
    }
}
