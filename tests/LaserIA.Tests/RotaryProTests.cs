using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using Xunit;

namespace LaserIA.Tests;

public sealed class RotaryProTests
{
    [Fact]
    public void FullWrapWidth_ComputesCircumferencePlusOverlap()
    {
        double w = RotaryCalculator.ComputeFullWrapWidthMm(80.0, 0.2);
        Assert.Equal(Math.Round(Math.PI * 80.0 + 0.2, 3), w);
    }

    [Fact]
    public void ConeWarp_CylinderIdentity_And_ConeBending()
    {
        var line = new List<(double X, double Y)> { (0, 0), (40, 0), (40, 30), (0, 30) };

        // Cylinder (D1 == D2) leaves points unchanged
        var cyl = RotaryGeometryEngine.ApplyConeWarpToPoints(line, 75.0, 75.0, 120.0);
        Assert.Equal(line.Count, cyl.Count);
        Assert.Equal(40.0, cyl[1].X, 3);

        // Tapered cone (D1 > D2) curves straight lines into an arc
        var cone = RotaryGeometryEngine.ApplyConeWarpToPoints(line, 90.0, 60.0, 120.0);
        Assert.True(cone.Count > line.Count, "Segments longer than 0.5mm must be subdivided.");
        Assert.Contains(cone, p => Math.Abs(p.X - 0.0) > 0.01 && Math.Abs(p.X - 40.0) > 0.01);

        // Reverse cone (D2 > D1) also works cleanly
        var revCone = RotaryGeometryEngine.ApplyConeWarpToPoints(line, 60.0, 90.0, 120.0);
        Assert.True(revCone.Count > line.Count);

        // Image cone warp preserves dimensions
        var img = new GrayscaleImage(40, 30);
        Array.Fill(img.Pixels, (byte)120);
        var warpedImg = RotaryGeometryEngine.ApplyConeWarpToImage(img, 40, 30, 90, 60, 100);
        Assert.Equal(40, warpedImg.Width);
        Assert.Equal(30, warpedImg.Height);
    }

    [Fact]
    public void SplitMarking_ProducesMonotonicStripOrdering()
    {
        var gcode = "G90\nG21\nF1500\nG0 X0 Y0 S0\nM4 S500\nG1 X20 Y0\nG1 X20 Y12\nG1 X0 Y12\nG1 X0 Y0\nM5 S0";
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(gcode.Split('\n')), "SplitTest", 1000);

        var split = RotaryGeometryEngine.ApplySplitMarking(doc, 3.0);
        Assert.Contains("Faixa 1/", split);
        Assert.Contains("Faixa 4/", split);

        // Verify strip markers appear strictly in ascending order
        int i1 = split.IndexOf("Faixa 1/", StringComparison.Ordinal);
        int i2 = split.IndexOf("Faixa 2/", StringComparison.Ordinal);
        int i3 = split.IndexOf("Faixa 3/", StringComparison.Ordinal);
        int i4 = split.IndexOf("Faixa 4/", StringComparison.Ordinal);
        Assert.True(i1 >= 0 && i2 > i1 && i3 > i2 && i4 > i3);
    }

    [Fact]
    public void TranslateToFourthAxisA_DegreesAndMm()
    {
        var doc = new GCodeDocument();
        double diam = 100.0;
        double circ = Math.PI * diam;
        string yQuarter = (circ * 0.25).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        doc.LoadBaseCommands(GCodeParser.ParseLines(new[]
        {
            "G90", "G21", "G0 X10 Y0 S0", "M3 S500", $"G1 X10 Y{yQuarter}"
        }), "AxisATest", 1000);

        string gDeg = RotaryProfileService.TranslateDocumentToFourthAxisA(doc, diam, inDegrees: true);
        Assert.Contains("A90", gDeg);
        Assert.DoesNotContain("Y", gDeg.Split('\n').First(l => l.Contains("A90")));

        string gMm = RotaryProfileService.TranslateDocumentToFourthAxisA(doc, diam, inDegrees: false);
        Assert.Contains($"A{(circ * 0.25).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}", gMm);
    }

    [Fact]
    public async Task RotaryProfileService_BackupApplyAndRestore_OnEmulator()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);
        var svc = new RotaryProfileService();
        var cfg = new RotaryProfileSettings
        {
            RotaryMaxSpeedMmMin = 1100,
            RotaryAccelMmSec2 = 65,
            StepsPerMmRotary = 142.5,
            DisableHomingAndSoftLimits = true
        };

        var act1 = await svc.ActivateRotaryProfileAsync(mc, cfg);
        Assert.True(act1.Success);
        Assert.True(cfg.IsRotaryActive);
        Assert.Equal(80.0, cfg.BackupFlatGrblParams[101]);
        Assert.Equal(6000.0, cfg.BackupFlatGrblParams[111]);

        var rotSettings = await mc.ReadGrblSettingsAsync();
        Assert.Equal(142.5, rotSettings[101], 2);
        Assert.Equal(1100.0, rotSettings[111], 2);
        Assert.Equal(65.0, rotSettings[121], 2);
        Assert.Equal(0.0, rotSettings[22], 2);

        // Activating again MUST NOT overwrite flat backup
        await svc.ActivateRotaryProfileAsync(mc, cfg);
        Assert.Equal(80.0, cfg.BackupFlatGrblParams[101]);

        // Restore flat bed parameters exactly
        var rest = await svc.RestoreFlatProfileAsync(mc, cfg);
        Assert.True(rest.Success);
        Assert.False(cfg.IsRotaryActive);
        var flatSettings = await mc.ReadGrblSettingsAsync();
        Assert.Equal(80.0, flatSettings[101], 2);
        Assert.Equal(6000.0, flatSettings[111], 2);
        Assert.Equal(1.0, flatSettings[22], 2);
    }

    [Fact]
    public void FramingGenerator_RotaryCenterline_RunsAlongCenterY()
    {
        var doc = new GCodeDocument();
        doc.LoadBaseCommands(GCodeParser.ParseLines(new[]
        {
            "G90", "G21", "G0 X10 Y20 S0", "M3 S500", "G1 X50 Y20", "G1 X50 Y60", "G1 X10 Y60", "G1 X10 Y20", "M5 S0"
        }), "RotFrame", 1000);

        string g = FramingGenerator.GenerateFramingGCode(doc, FramingMode.RotaryCenterline, 2000, 10, 1000, 1);
        Assert.Contains("RotaryCenterline", g);
        Assert.Contains("G0 X10 Y40", g);
        Assert.Contains("G1 X50 Y40", g);
    }
}
