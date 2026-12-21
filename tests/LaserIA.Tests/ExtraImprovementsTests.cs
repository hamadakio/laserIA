using System.Text;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Services;
using SkiaSharp;
using Xunit;

namespace LaserIA.Tests;

public sealed class ExtraImprovementsTests
{
    [Fact]
    public async Task JobRecovery_CheckpointAndResume_ShouldReconstructModalStateAndRun()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Rec_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new JobRecoveryService(tmpDir);
            var lines = new List<string>
            {
                "G90",
                "G21",
                "M8",
                "F2400",
                "G0 X20 Y30",
                "M3 S500",
                "G1 X50 Y30",
                "G1 X50 Y60",
                "M5 S0",
                "M9"
            };

            svc.SaveStart("Chaveiro Lote", lines, TimeSpan.FromSeconds(10));
            svc.UpdateProgress(6);
            svc.MarkFinished("Cancelled", 6);

            var reloaded = new JobRecoveryService(tmpDir).LoadCheckpoint();
            Assert.NotNull(reloaded);
            Assert.True(reloaded!.CanResume);
            Assert.Equal(6, reloaded.LastCompletedLine);

            var resumed = JobRecoveryService.BuildResumeLines(reloaded.Lines, 7);
            Assert.Contains("F2400", resumed);
            Assert.Contains("G0 X20 Y30", resumed);
            Assert.Contains("M8", resumed);
            Assert.Contains("M3 S500", resumed);
            Assert.Contains("G1 X50 Y30", resumed);

            await using var mc = new MachineController();
            await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);
            JobCompletionEvent? done = null;
            mc.JobFinished += ev => done = ev;

            await mc.StartStreamingAsync(reloaded.Lines, StreamingMode.Buffered, startFromLine: 7, jobName: "Retomada");
            var timeout = DateTime.UtcNow.AddSeconds(5);
            while (done == null && DateTime.UtcNow < timeout)
                await Task.Delay(40);

            Assert.NotNull(done);
            Assert.Equal("Completed", done!.Status);

            svc.Clear();
            Assert.Null(svc.LoadCheckpoint());
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void JobHistoryService_ShouldPersistAndComputeStats()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "LaserIA_Hist_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new JobHistoryService(tmpDir);
            var e1 = svc.Record(new JobHistoryEntry
            {
                JobName = "Job A",
                Status = "Completed",
                CompletedLines = 100,
                TotalLines = 100,
                EstimatedSeconds = 60,
                ActualSeconds = 90,
                AreaCm2 = 50,
                EstimatedCost = 2.5
            });
            svc.Record(new JobHistoryEntry
            {
                JobName = "Job B",
                Status = "Cancelled",
                CompletedLines = 40,
                TotalLines = 100,
                EstimatedSeconds = 60,
                ActualSeconds = 30,
                AreaCm2 = 50,
                EstimatedCost = 2.5
            });

            var reloaded = new JobHistoryService(tmpDir);
            var stats = reloaded.GetStats();
            Assert.Equal(2, stats.TotalJobs);
            Assert.Equal(1, stats.CompletedJobs);
            Assert.Equal(2.0, stats.TotalMinutesRun, 1);
            Assert.Equal(50.0, stats.TotalAreaCm2, 1);
            Assert.Equal(2.5, stats.TotalEstimatedCost, 2);
            Assert.Equal(1.5, stats.TimeCalibrationRatio, 2);

            Assert.True(reloaded.Delete(e1.Id));
            Assert.Single(reloaded.GetAll());
            reloaded.Clear();
            Assert.Empty(reloaded.GetAll());
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void CutAround_KerfAndTabs_ShouldOffsetOuterAndEmitTabJumps()
    {
        var doc = new GCodeDocument();
        doc.LoadFromText("G90\nG21\nG0 X20 Y20\nM3 S500 F1000\nG1 X60 Y20\nG1 X60 Y60\nG1 X20 Y60\nG1 X20 Y20\nM5 S0", "Square", 1000);

        var cfgNoKerf = new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Rectangle, MarginMm = 0, KerfMm = 0, TabCount = 0 };
        CutAroundGenerator.ApplyToDocument(doc, cfgNoKerf, 1000);
        double wNoKerf = doc.CutAroundPolygon.Max(p => p.X) - doc.CutAroundPolygon.Min(p => p.X);

        var cfgKerfTabs = new CutAroundConfig { Enabled = true, Shape = CutAroundShape.Rectangle, MarginMm = 0, KerfMm = 0.6, TabCount = 4, TabWidthMm = 2.0 };
        CutAroundGenerator.ApplyToDocument(doc, cfgKerfTabs, 1000);
        double wKerf = doc.CutAroundPolygon.Max(p => p.X) - doc.CutAroundPolygon.Min(p => p.X);

        // Outer kerf offset should widen by full KerfMm (+0.3 left and +0.3 right = +0.6mm)
        Assert.InRange(wKerf - wNoKerf, 0.5, 0.7);
        int tabOffCount = doc.CutAroundCommands.Count(c => c.RawLine.Trim() == "M5 S0" && c.StepKind == GCodeStepKind.CutAround);
        Assert.True(tabOffCount >= 5, $"Expected multiple M5 S0 breaks for 4 tabs, got {tabOffCount}.");
    }

    [Fact]
    public void TrueTypeFontEngine_ShouldListFontsAndGenerateOutlineAndFillGCode()
    {
        var fonts = TrueTypeFontEngine.ListInstalledFonts();
        Assert.NotEmpty(fonts);
        Assert.Equal(TrueTypeFontEngine.HersheyLabel, fonts[0]);

        string chosen = fonts.FirstOrDefault(f => f.Equals("Arial", StringComparison.OrdinalIgnoreCase))
                        ?? fonts.FirstOrDefault(TrueTypeFontEngine.IsTrueTypeFont)
                        ?? TrueTypeFontEngine.HersheyLabel;

        var sbOutline = new StringBuilder();
        TrueTypeFontEngine.AppendTextGCode(sbOutline, "LASER", 50, 50, 12, 2000, 500, "M4", chosen, fill: false);
        Assert.Contains("G1 ", sbOutline.ToString());

        var sbFill = new StringBuilder();
        TrueTypeFontEngine.AppendTextGCode(sbFill, "OK", 50, 50, 12, 2000, 500, "M4", chosen, fill: true, fillIntervalMm: 0.4);
        Assert.True(sbFill.Length >= sbOutline.Length * 0.5);
    }

    [Fact]
    public async Task ProjectPackage_ExportAndImport_ShouldRoundTripImageCutAroundAndJig()
    {
        var settings = new AppSettings();
        await using var mc = new MachineController();
        var cam = new CameraStateService(settings);
        var ws = new WorkspaceStateService(settings, mc, cam);

        using var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(SKColors.White);
        for (int y = 6; y < 26; y++)
            for (int x = 6; x < 26; x++)
                bmp.SetPixel(x, y, new SKColor(20, 20, 20));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        ws.LoadActiveImage(data.ToArray(), "logo.png", autoBuildInitialEngraving: true);
        ws.ApplyCutAround(new CutAroundConfig { Enabled = true, Shape = CutAroundShape.RoundedRectangle, MarginMm = 2.0, KerfMm = 0.2, TabCount = 2 });
        ws.SetActiveJig(new JigPreset { Name = "Jig Teste", GridCols = 2, GridRows = 2, DiameterMm = 40 });

        var pkg = ws.ExportProjectPackage();
        Assert.NotNull(pkg.ActiveImageBase64);
        Assert.NotNull(pkg.CutAroundConfig);
        Assert.Equal(2, pkg.CutAroundConfig!.TabCount);

        var ws2 = new WorkspaceStateService(settings, mc, cam);
        ws2.ImportProjectPackage(pkg);
        var snap = ws2.GetSnapshotInfo();
        Assert.True(snap.HasActiveImage);
        Assert.Equal("logo.png", snap.ActiveImageName);
        Assert.True(snap.CutAround.Enabled);
        Assert.Equal(2, snap.CutAround.TabCount);
        Assert.Equal("Jig Teste", snap.ActiveJig?.Name);
    }

    [Fact]
    public void Overscan_NearestNeighborOptimizer_RampTest_AndRemotePin_ShouldWork()
    {
        // Overscan extends X moves beyond burning span [10..30]
        using var bmp = new SKBitmap(20, 10, SKColorType.Bgra8888, SKAlphaType.Opaque);
        bmp.Erase(new SKColor(30, 30, 30));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var res = RasterGCodeGenerator.Generate(data.ToArray(), new RasterJobRequest
        {
            Tool = RasterToolMode.Line2Line,
            WidthMm = 20,
            HeightMm = 10,
            OffsetXMm = 10,
            OffsetYMm = 10,
            QualityLinesPerMm = 1.0,
            OverscanMm = 3.0,
            SpeedMmMin = 3000,
            MaxPowerPct = 50,
            MaxPwm = 1000
        });
        Assert.Contains("Overscan: 3mm", res.GCode);
        Assert.Contains("X7 ", res.GCode);  // 10 - 3mm lead-in
        Assert.Contains("X33 ", res.GCode); // 30 + 3mm lead-out

        // Nearest-neighbor optimizer reduces total travel distance
        var shuffled = new List<List<(double X, double Y)>>
        {
            new() { (100, 100), (110, 100) },
            new() { (5, 5), (15, 5) },
            new() { (90, 95), (100, 95) },
            new() { (16, 5), (25, 5) }
        };
        double TravelDist(List<List<(double X, double Y)>> list)
        {
            double d = 0, cx = 0, cy = 0;
            foreach (var p in list)
            {
                d += Math.Sqrt(Math.Pow(p[0].X - cx, 2) + Math.Pow(p[0].Y - cy, 2));
                cx = p[^1].X; cy = p[^1].Y;
            }
            return d;
        }
        var optimized = VectorPathOptimizer.OptimizePolylines(shuffled, allowReversal: true, 0, 0);
        Assert.True(TravelDist(optimized) < TravelDist(shuffled));

        // Focus Ramp Test
        var ramp = MaterialTestGenerator.GenerateRampTestGCode(100, 4, 3.0, 1500, 35, 1000);
        Assert.Contains("Focus Ramp Test", ramp);
        Assert.Contains("G1 X105", ramp);

        // Remote PIN clamping
        var settings = new AppSettings();
        settings.Notifications.RemoteControlPin = "  4321  ";
        settings.ValidateAndClamp();
        Assert.Equal("4321", settings.Notifications.RemoteControlPin);
    }
}
