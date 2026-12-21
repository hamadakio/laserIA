using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Settings;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class CreativeCommerceTests
{
    [Fact]
    public void PhotoStudioProcessor_RemoveBackground_CleansUniformBorderOnly()
    {
        using var bmp = new SKBitmap(60, 60, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(180, 210, 230)); // light blue uniform background
            using var fg = new SKPaint { Color = new SKColor(20, 20, 20) };
            c.DrawRect(new SKRect(20, 20, 40, 40), fg);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var gray = PhotoStudioProcessor.ProcessToGrayscale(data.ToArray(), new PhotoStudioOptions { RemoveBackground = true, AutoTrimMargins = false, BackgroundTolerance = 25 });
        Assert.Equal(255, gray[0, 0]);
        Assert.True(gray[30, 30] < 50, "Center dark object must stay intact.");
    }

    [Fact]
    public async Task PhotoStudioAutoCurator_InvertsDarkMaterial_AndPicksAtkinson()
    {
        var settings = new AppSettings();
        var curator = new PhotoStudioAutoCurator(new UnifiedAiClient(), settings);
        var slate = await curator.CurateAsync(Array.Empty<byte>(), "Ardósia preta", useAiVision: false);
        Assert.True(slate.DarkMaterialInverted);
        Assert.True(slate.PhotoOptions.Invert);
        Assert.Equal(DitheringAlgorithm.Atkinson, slate.RecommendedDithering);

        var mdf = await curator.CurateAsync(Array.Empty<byte>(), "MDF 3mm", useAiVision: false);
        Assert.False(mdf.DarkMaterialInverted);
    }

    [Fact]
    public void SketchToLaserConverter_SeparatesOuterCutAndInnerEngrave()
    {
        using var bmp = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.White);
            using var pen = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
            c.DrawRect(new SKRect(30, 30, 170, 170), pen); // outer contour
            c.DrawCircle(100, 100, 25, pen);              // inner detail
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var res = SketchToLaserConverter.Convert(data.ToArray(), targetWidthMm: 120.0);
        Assert.Contains("<svg", res.SvgContent);
        Assert.Contains("#F97316", res.SvgContent); // Cut layer
        Assert.Contains("#38BDF8", res.SvgContent); // Engrave layer
        Assert.True(res.OuterCutCount >= 1);
        Assert.True(res.InnerEngraveCount >= 1);
    }

    [Fact]
    public async Task OrderToBatchParser_ExtractsItemsSheetsAndQuoteOffline()
    {
        var settings = new AppSettings();
        settings.Machine.BedWidthMm = 300;
        settings.Machine.BedHeightMm = 300;
        var parser = new OrderToBatchParser(new UnifiedAiClient(), settings);

        var q = await parser.ParseOrderAsync("15 chaveiros personalizados, 2 placas 20x10 cm @minhaloja", marginPercent: 100, useAi: false);
        Assert.Equal(17, q.TotalUnits);
        Assert.True(q.SheetsRequired >= 1);
        Assert.True(q.SuggestedSalePrice > q.EstimatedMaterialCost);
        Assert.NotNull(q.ReadyJigBatch);
        Assert.Contains(q.Items, i => i.QrPayload != null && i.QrPayload.Contains("instagram.com/minhaloja"));
    }

    [Theory]
    [InlineData(MockupMaterial.MdfRaw)]
    [InlineData(MockupMaterial.LeatherBrown)]
    [InlineData(MockupMaterial.SlateStone)]
    [InlineData(MockupMaterial.BlackThermalTumbler)]
    public void ProductMockupRenderer_GeneratesValidPngForAllMaterials(MockupMaterial mat)
    {
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(new[]
        {
            "G90", "G21", "G0 X10 Y10 S0", "M4 S700", "G1 X50 Y10", "G1 X50 Y40", "G1 X10 Y40", "G1 X10 Y10", "M5 S0"
        }), "MockupJob", 1000);

        byte[] png = ProductMockupRenderer.RenderLocalMockupPng(doc, mat, 640, 480);
        Assert.True(png.Length > 1000);
        // PNG magic bytes
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]);
        Assert.Equal(0x4E, png[2]);
        Assert.Equal(0x47, png[3]);
    }
}
