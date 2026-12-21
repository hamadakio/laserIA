using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class VisionAndWorkshopTests
{
    [Fact]
    public void ScrapDetector_DetectsBrightRectAndPlacesPart()
    {
        using var bmp = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(20, 20, 20)); // dark bed
            using var paint = new SKPaint { Color = new SKColor(220, 200, 170) }; // bright MDF scrap
            canvas.DrawRect(new SKRect(40, 60, 140, 160), paint);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var regions = ScrapDetector.DetectScrapRegions(data.ToArray(), 200.0, 200.0);
        Assert.NotEmpty(regions);

        var place = ScrapDetector.FindBestPlacement(regions, 40.0, 30.0, 5.0);
        Assert.True(place.Found);
        Assert.InRange(place.PlaceXMm, 40.0, 100.0);
    }

    [Fact]
    public void PrintAndCutAligner_SolvesRotationScaleAndTranslation()
    {
        var design = new List<(double X, double Y)> { (0, 0), (100, 0), (0, 80) };
        double rad = 5.0 * Math.PI / 180.0;
        double scale = 1.02;
        double tx0 = 12.5, ty0 = -4.0;
        var observed = design.Select(p => (
            (p.X * Math.Cos(rad) - p.Y * Math.Sin(rad)) * scale + tx0,
            (p.X * Math.Sin(rad) + p.Y * Math.Cos(rad)) * scale + ty0
        )).ToList();

        var tx = PrintAndCutAligner.SolveTransform(design, observed);
        Assert.True(tx.ResidualErrorMm < 0.05);
        Assert.InRange(tx.RotationDeg, 4.9, 5.1);

        string g = PrintAndCutAligner.TransformGCode("G0 X0 Y0\nG1 X100 Y0", tx);
        Assert.Contains("X12.5", g);
    }

    [Fact]
    public void PassThroughSplitter_SplitsTallJobWithRegistrationMarks()
    {
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(new[]
        {
            "G90", "G21", "G0 X10 Y0 S0", "M3 S800", "G1 X60 Y0", "G1 X60 Y250", "G1 X10 Y250", "G1 X10 Y0", "M5 S0"
        }), "TallSign", 1000);

        var res = PassThroughSplitter.Split(doc, 100.0, 10.0);
        Assert.True(res.SectionCount >= 3);
        Assert.Equal(2, res.Sections[0].RegistrationMarksTopMm.Count);
        Assert.Contains("Marcas de Registro", res.Sections[0].GCode);
    }

    [Fact]
    public void VisualSafetySentinel_RejectsSingleSpark_TriggersOnPersistentFire()
    {
        var settings = new AppSettings();
        settings.VisualSentinel.Enabled = true;
        settings.VisualSentinel.ConsecutiveFramesRequired = 2;
        settings.VisualSentinel.ActionOnAnomaly = SentinelAction.EmergencyStop;

        using var sentinel = new VisualSafetySentinel(settings);
        using var calm = new SKBitmap(80, 80, SKColorType.Bgra8888, SKAlphaType.Opaque);
        calm.Erase(new SKColor(40, 40, 40));

        using var flare = new SKBitmap(80, 80, SKColorType.Bgra8888, SKAlphaType.Opaque);
        flare.Erase(new SKColor(40, 40, 40));
        using (var c = new SKCanvas(flare))
        {
            using var p = new SKPaint { Color = new SKColor(255, 220, 90) };
            c.DrawRect(new SKRect(20, 20, 45, 45), p);
        }

        // Baseline
        Assert.Null(sentinel.ProcessFrame(calm));
        // Single spark frame -> must NOT trigger
        Assert.Null(sentinel.ProcessFrame(flare));
        // Return calm -> resets streak
        Assert.Null(sentinel.ProcessFrame(calm));
        // 2 consecutive flare frames -> MUST trigger EmergencyStop
        Assert.Null(sentinel.ProcessFrame(flare));
        SentinelAction? executed = null;
        var alert = sentinel.ProcessFrame(flare, a => { executed = a; return Task.CompletedTask; });
        Assert.NotNull(alert);
        Assert.Equal("Fire", alert!.Kind);
        Assert.Equal(SentinelAction.EmergencyStop, executed);
    }

    [Fact]
    public async Task MachineController_PostJobExhaustCountdown_CompletesCleanly()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);

        var statuses = new List<string>();
        var done = new TaskCompletionSource<JobCompletionEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        mc.JobProgressUpdated += p => statuses.Add(p.Status);
        mc.JobFinished += ev => done.TrySetResult(ev);

        await mc.StartStreamingAsync(
            new[] { "G90", "G21", "G0 X5 Y5 S0", "M5 S0" },
            StreamingMode.Buffered,
            exhaustPostJobSeconds: 1,
            exhaustOnCmd: "M7",
            exhaustOffCmd: "M9");

        var ev = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Completed", ev.Status);
        Assert.Contains("Exhausting", statuses);
    }

    [Fact]
    public void LaserHourMeterService_WeightsPowerNonLinearly_AndResetsTasks()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"laseria_maint_{Guid.NewGuid():N}.json");
        try
        {
            var meter = new LaserHourMeterService(tempFile);
            double wLow = LaserHourMeterService.ComputePowerWeight(0.3);
            double wHigh = LaserHourMeterService.ComputePowerWeight(1.0);
            Assert.True(wHigh > wLow * 3.0);

            // Simulate 7h at 100% power (7 * 1.8 = 12.6 weighted hours -> triggers 10h lens clean!)
            meter.RecordUsageDirect(TimeSpan.FromHours(7), TimeSpan.FromHours(7), 1.0);
            var st = meter.GetStatus();
            Assert.True(st.HasDueAlerts);
            Assert.Contains(st.Tasks, t => t.Id == "lens_clean" && t.IsDue);

            Assert.True(meter.ResetTask("lens_clean", "Lente limpa com álcool isopropílico"));
            var after = meter.GetStatus();
            Assert.False(after.Tasks.First(t => t.Id == "lens_clean").IsDue);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
