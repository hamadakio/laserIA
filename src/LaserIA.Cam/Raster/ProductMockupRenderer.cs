using LaserIA.Core.GCode;
using SkiaSharp;

namespace LaserIA.Cam.Raster;

public enum MockupMaterial
{
    MdfRaw = 0,
    PineWood = 1,
    LeatherBrown = 2,
    LeatherBlack = 3,
    SlateStone = 4,
    BlackAcrylic = 5,
    BlackThermalTumbler = 6
}

public static class ProductMockupRenderer
{
    public static byte[] RenderLocalMockupPng(
        GCodeDocument doc,
        MockupMaterial material = MockupMaterial.MdfRaw,
        int widthPx = 900,
        int heightPx = 680)
    {
        widthPx = Math.Clamp(widthPx, 320, 1920);
        heightPx = Math.Clamp(heightPx, 240, 1440);

        using var bmp = new SKBitmap(widthPx, heightPx, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);

        // Studio tabletop gradient background
        using (var bgPaint = new SKPaint())
        {
            bgPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(widthPx, heightPx),
                new[] { new SKColor(28, 32, 40), new SKColor(15, 19, 26) },
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, widthPx, heightPx, bgPaint);
        }

        // Workpiece card geometry
        float pad = Math.Min(widthPx, heightPx) * 0.12f;
        var cardRect = new SKRect(pad, pad, widthPx - pad, heightPx - pad);
        float corner = material == MockupMaterial.BlackThermalTumbler ? 28f : 18f;

        // Soft realistic drop shadow
        using (var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 150), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18f), IsAntialias = true })
        {
            var shRect = cardRect;
            shRect.Offset(10f, 14f);
            canvas.DrawRoundRect(shRect, corner, corner, shadow);
        }

        // Material surface texture fill
        canvas.Save();
        using (var clipPath = new SKPath())
        {
            clipPath.AddRoundRect(cardRect, corner, corner);
            canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);
            DrawMaterialTexture(canvas, cardRect, material);
        }
        canvas.Restore();

        // Laser-cut toasted bevel edge border
        var edgeColor = material switch
        {
            MockupMaterial.MdfRaw or MockupMaterial.PineWood => new SKColor(72, 42, 20),
            MockupMaterial.LeatherBrown => new SKColor(48, 25, 12),
            MockupMaterial.SlateStone => new SKColor(70, 74, 80),
            _ => new SKColor(65, 72, 82)
        };
        using (var edgePaint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 4f, Color = edgeColor, IsAntialias = true })
            canvas.DrawRoundRect(cardRect, corner, corner, edgePaint);

        // Project toolpath segments centered inside the workpiece card
        var bounds = doc.DrawingBounds.IsValid ? doc.DrawingBounds : doc.TotalBounds;
        if (bounds.IsValid && doc.Segments.Count > 0)
        {
            float innerPad = Math.Min(cardRect.Width, cardRect.Height) * 0.14f;
            float availW = Math.Max(20f, cardRect.Width - innerPad * 2f);
            float availH = Math.Max(20f, cardRect.Height - innerPad * 2f);
            float scale = (float)Math.Min(availW / Math.Max(0.1, bounds.Width), availH / Math.Max(0.1, bounds.Height));
            float offX = cardRect.MidX - (float)bounds.CenterX * scale;
            float offY = cardRect.MidY + (float)bounds.CenterY * scale;

            var burnBase = material switch
            {
                MockupMaterial.MdfRaw => new SKColor(58, 34, 18),
                MockupMaterial.PineWood => new SKColor(72, 40, 18),
                MockupMaterial.LeatherBrown => new SKColor(38, 20, 10),
                MockupMaterial.LeatherBlack => new SKColor(150, 138, 120),
                MockupMaterial.SlateStone => new SKColor(220, 224, 228),
                MockupMaterial.BlackAcrylic => new SKColor(225, 232, 240),
                MockupMaterial.BlackThermalTumbler => new SKColor(218, 222, 228), // bare brushed stainless reveal!
                _ => new SKColor(50, 30, 16)
            };

            using var paint = new SKPaint { IsAntialias = true, StrokeCap = SKStrokeCap.Round, Style = SKPaintStyle.Stroke };
            int step = Math.Max(1, doc.Segments.Count / 22000);
            for (int i = 0; i < doc.Segments.Count; i += step)
            {
                var s = doc.Segments[i];
                if (s.Kind == SegmentKind.Travel) continue;
                byte alpha = (byte)Math.Clamp((int)Math.Round(100 + s.Power01 * 155), 80, 255);
                paint.Color = s.Kind == SegmentKind.Cut ? edgeColor : new SKColor(burnBase.Red, burnBase.Green, burnBase.Blue, alpha);
                paint.StrokeWidth = s.Kind == SegmentKind.Cut ? 2.2f : Math.Max(1.0f, 0.22f * scale);
                canvas.DrawLine(offX + (float)s.X1 * scale, offY - (float)s.Y1 * scale, offX + (float)s.X2 * scale, offY - (float)s.Y2 * scale, paint);
            }
        }

        // Watermark tag
        using (var badgeBg = new SKPaint { Color = new SKColor(10, 15, 24, 190), IsAntialias = true })
            canvas.DrawRoundRect(new SKRect(16, heightPx - 44, 290, heightPx - 14), 8, 8, badgeBg);
        using (var tf = new SKFont(SKTypeface.Default, 14f))
        using (var txtPaint = new SKPaint { Color = new SKColor(226, 232, 240), IsAntialias = true })
            canvas.DrawText($"Mockup LaserIA • {material}", 28, heightPx - 24, tf, txtPaint);

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 95);
        return data.ToArray();
    }

    private static void DrawMaterialTexture(SKCanvas canvas, SKRect rect, MockupMaterial mat)
    {
        var rng = new Random(1337);
        switch (mat)
        {
            case MockupMaterial.MdfRaw:
                canvas.DrawRect(rect, new SKPaint { Color = new SKColor(188, 148, 106) });
                for (int i = 0; i < 650; i++)
                {
                    float x = rect.Left + (float)rng.NextDouble() * rect.Width;
                    float y = rect.Top + (float)rng.NextDouble() * rect.Height;
                    byte a = (byte)rng.Next(12, 36);
                    canvas.DrawCircle(x, y, 1.0f + (float)rng.NextDouble() * 2.5f, new SKPaint { Color = rng.Next(2) == 0 ? new SKColor(120, 82, 48, a) : new SKColor(218, 184, 144, a) });
                }
                break;

            case MockupMaterial.PineWood:
                canvas.DrawRect(rect, new SKPaint { Color = new SKColor(214, 174, 120) });
                using (var gp = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2.0f, IsAntialias = true })
                {
                    for (float y = rect.Top; y < rect.Bottom; y += 9f)
                    {
                        gp.Color = new SKColor(162, 118, 68, (byte)rng.Next(25, 65));
                        using var path = new SKPath();
                        path.MoveTo(rect.Left, y);
                        path.CubicTo(rect.Left + rect.Width * 0.33f, y + (float)(rng.NextDouble() * 14 - 7),
                                     rect.Left + rect.Width * 0.66f, y + (float)(rng.NextDouble() * 14 - 7),
                                     rect.Right, y + (float)(rng.NextDouble() * 8 - 4));
                        canvas.DrawPath(path, gp);
                    }
                }
                break;

            case MockupMaterial.LeatherBrown:
                canvas.DrawRect(rect, new SKPaint { Color = new SKColor(122, 74, 42) });
                for (int i = 0; i < 1100; i++)
                {
                    float x = rect.Left + (float)rng.NextDouble() * rect.Width;
                    float y = rect.Top + (float)rng.NextDouble() * rect.Height;
                    canvas.DrawCircle(x, y, 2.0f, new SKPaint { Color = new SKColor(78, 42, 20, (byte)rng.Next(20, 48)) });
                }
                break;

            case MockupMaterial.LeatherBlack:
                canvas.DrawRect(rect, new SKPaint { Color = new SKColor(34, 36, 40) });
                for (int i = 0; i < 900; i++)
                {
                    float x = rect.Left + (float)rng.NextDouble() * rect.Width;
                    float y = rect.Top + (float)rng.NextDouble() * rect.Height;
                    canvas.DrawCircle(x, y, 1.8f, new SKPaint { Color = new SKColor(60, 64, 70, (byte)rng.Next(18, 40)) });
                }
                break;

            case MockupMaterial.SlateStone:
                canvas.DrawRect(rect, new SKPaint { Color = new SKColor(52, 56, 62) });
                for (int i = 0; i < 800; i++)
                {
                    float x = rect.Left + (float)rng.NextDouble() * rect.Width;
                    float y = rect.Top + (float)rng.NextDouble() * rect.Height;
                    byte v = (byte)rng.Next(36, 86);
                    canvas.DrawRect(x, y, 3f + (float)rng.NextDouble() * 6f, 2f + (float)rng.NextDouble() * 4f, new SKPaint { Color = new SKColor(v, v, (byte)(v + 4), 45) });
                }
                break;

            case MockupMaterial.BlackThermalTumbler:
                using (var tPaint = new SKPaint())
                {
                    tPaint.Shader = SKShader.CreateLinearGradient(
                        new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Top),
                        new[] { new SKColor(18, 20, 24), new SKColor(62, 66, 74), new SKColor(28, 30, 36), new SKColor(14, 16, 20) },
                        new[] { 0f, 0.32f, 0.68f, 1f }, SKShaderTileMode.Clamp);
                    canvas.DrawRect(rect, tPaint);
                }
                break;

            default: // BlackAcrylic
                using (var aPaint = new SKPaint())
                {
                    aPaint.Shader = SKShader.CreateLinearGradient(
                        new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom),
                        new[] { new SKColor(22, 24, 28), new SKColor(10, 12, 16) }, SKShaderTileMode.Clamp);
                    canvas.DrawRect(rect, aPaint);
                }
                break;
        }
    }
}
