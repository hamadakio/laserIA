using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class ClosedLoopVisionTests
{
    [Fact]
    public void AutoReworkAnalyzer_DetectsOnlyUnburnedRegion()
    {
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(new[]
        {
            "G90", "G21", "F1200",
            "G0 X10 Y50 S0", "M4 S500", "G1 X40 Y50", "M5 S0",  // left half (burned dark)
            "G0 X60 Y50 S0", "M4 S500", "G1 X90 Y50", "M5 S0"   // right half (failed / bright)
        }), "ReworkTest", 1000);

        using var bmp = new SKBitmap(100, 100, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(220, 210, 195)); // bare MDF
            using var darkBurn = new SKPaint { Color = new SKColor(30, 20, 12), StrokeWidth = 8 };
            c.DrawLine(10, 50, 40, 50, darkBurn); // only left half darkened
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var res = AutoReworkAnalyzer.AnalyzeAndGenerateRework(data.ToArray(), doc, 100, 100, cellSizeMm: 10.0, minDarknessRatio: 0.35);
        Assert.True(res.NeedsRework);
        Assert.NotEmpty(res.ReworkGCode);
        Assert.All(res.FailedRegions, r => Assert.True(r.MinXMm >= 50.0, $"Only right unburned half should fail, got X={r.MinXMm}."));
    }

    [Fact]
    public void WorkpieceOrientationDetector_FindsTiltAngleAndUpperZone()
    {
        using var bmp = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(20, 20, 20));
            c.Translate(100, 100);
            c.RotateDegrees(-25); // bed Y+ is inverted relative to screen Y+, so CCW +25° on bed
            using var p = new SKPaint { Color = new SKColor(220, 200, 165) };
            c.DrawRect(new SKRect(-60, -25, 60, 25), p);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var wp = WorkpieceOrientationDetector.DetectPrimaryWorkpiece(data.ToArray(), 200, 200);
        Assert.NotNull(wp);
        Assert.InRange(wp!.AngleDeg, 21.0, 29.0);

        var sem = WorkpieceOrientationDetector.ComputeSemanticPlacement(wp, "centralize na parte superior acompanhando a inclinação", 20, 10);
        Assert.True(sem.Success);
        Assert.InRange(sem.RotateDeg, 21.0, 29.0);
    }

    [Fact]
    public void ObjectToCutoutExtractor_ExtractsInflatedCutoutPolygon()
    {
        using var bmp = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(235, 235, 235)); // bright bed
            using var obj = new SKPaint { Color = new SKColor(30, 35, 45) }; // dark tool/object 40x40
            c.DrawRect(new SKRect(80, 80, 120, 120), obj);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var res = ObjectToCutoutExtractor.ExtractCutout(data.ToArray(), 200, 200, clearanceMm: 2.0, darkObjectOnLightBed: true);
        Assert.True(res.Success);
        Assert.True(res.WidthMm >= 42.5, $"Expected width inflated by clearance (~44mm), got {res.WidthMm}");
        Assert.Contains("Object-to-Cutout", res.CutGCode);
    }

    [Fact]
    public void LensHealthHistoryService_FlagsDegradationOver15Percent()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"laseria_lens_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new LensHealthHistoryService(tempFile);
            svc.RecordSample("mdf-3mm", 0.80, 45);
            svc.RecordSample("mdf-3mm", 0.78, 48);
            svc.RecordSample("mdf-3mm", 0.82, 42);
            Assert.False(svc.AnalyzeTrend("mdf-3mm").IsDegrading);

            svc.RecordSample("mdf-3mm", 0.55, 110);
            svc.RecordSample("mdf-3mm", 0.52, 118);
            svc.RecordSample("mdf-3mm", 0.50, 125);
            var report = svc.AnalyzeTrend("mdf-3mm");
            Assert.True(report.IsDegrading);
            Assert.True(report.DropPercent > 15.0);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
