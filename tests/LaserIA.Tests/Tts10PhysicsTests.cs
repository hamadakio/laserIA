using LaserIA.Cam.Raster;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using Xunit;

namespace LaserIA.Tests;

public sealed class Tts10PhysicsTests
{
    [Fact]
    public void MachineProfileCatalog_HasAtLeast12Machines_IncludingTts10AndK40()
    {
        var list = MachineProfileCatalog.GetPopularMachines();
        Assert.True(list.Count >= 12);

        var tts10 = MachineProfileCatalog.GetById("twotrees-tts10-pro");
        Assert.NotNull(tts10);
        Assert.Equal(300, tts10!.Profile.BedWidthMm);
        Assert.Equal(300, tts10.Profile.BedHeightMm);
        Assert.Equal(10, tts10.Profile.OpticalPowerWatts);
        Assert.Equal(0.08, tts10.Profile.LaserSpotMm);
        Assert.Equal(23, tts10.Profile.ManualFocusDistanceMm);
        Assert.False(tts10.Profile.HasMotorizedZ);

        var k40 = MachineProfileCatalog.GetById("k40-co2-40w");
        Assert.NotNull(k40);
        Assert.Equal(LaserType.CO2, k40!.Profile.LaserType);
    }

    [Theory]
    [InlineData("PVC 3mm")]
    [InlineData("adesivo vinil")]
    [InlineData("policarbonato cristal")]
    [InlineData("plástico ABS")]
    [InlineData("teflon PTFE")]
    public void MaterialPhysicsGuard_BlocksToxicMaterials_RegardlessOfLaserType(string mat)
    {
        Assert.Equal(MaterialSafetyVerdict.BlockedToxic, MaterialPhysicsGuard.Evaluate(mat, LaserType.Diode).Verdict);
        Assert.Equal(MaterialSafetyVerdict.BlockedToxic, MaterialPhysicsGuard.Evaluate(mat, LaserType.CO2).Verdict);
    }

    [Theory]
    [InlineData("vidro")]
    [InlineData("acrilico cristal 3mm")]
    [InlineData("acrílico transparente")]
    [InlineData("espelho")]
    [InlineData("azulejo branco")]
    public void MaterialPhysicsGuard_RequiresPrepOnDiode450nm_SafeForGlassOnCo2(string mat)
    {
        var diode = MaterialPhysicsGuard.Evaluate(mat, LaserType.Diode);
        Assert.Equal(MaterialSafetyVerdict.RequiresSurfacePrep, diode.Verdict);
        Assert.NotEmpty(diode.PrepSteps);

        if (mat.Contains("vidro") || mat.Contains("acril"))
            Assert.Equal(MaterialSafetyVerdict.Safe, MaterialPhysicsGuard.Evaluate(mat, LaserType.CO2).Verdict);
    }

    [Fact]
    public void SpotAndKinematicsOptimizer_FinerIntervalForSlateThanMdf()
    {
        var tts10 = MachineProfileCatalog.GetById("twotrees-tts10-pro")!.Profile;
        var slate = SpotAndKinematicsOptimizer.Optimize(null, "Ardósia", tts10);
        var mdf = SpotAndKinematicsOptimizer.Optimize(null, "MDF 3mm", tts10);

        Assert.True(slate.LineIntervalMm < mdf.LineIntervalMm, "Slate should use finer spot spacing than MDF.");
        Assert.True(slate.RecommendedLinesPerMm > mdf.RecommendedLinesPerMm);
        Assert.Equal(400, mdf.RecommendedYAccelMmSec2);
    }

    [Fact]
    public async Task MachineController_ManualZStepDirective_PausesAndResumesOnConfirm()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);

        var promptTcs = new TaskCompletionSource<ManualFocusPrompt>(TaskCreationOptions.RunContinuationsAsynchronously);
        var doneTcs = new TaskCompletionSource<JobCompletionEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        mc.ManualFocusRequired += p => promptTcs.TrySetResult(p);
        mc.JobFinished += e => doneTcs.TrySetResult(e);

        await mc.StartStreamingAsync(new[]
        {
            "G90", "G21", "G0 X5 Y5 S0", "M3 S500", "G1 X10 Y5", "M5 S0",
            "; @MANUAL_Z_STEP delta=-2.0 pass=2/2",
            "M3 S500", "G1 X15 Y5", "M5 S0"
        }, StreamingMode.Buffered);

        var prompt = await promptTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2.0, prompt.DeltaMm);
        Assert.Equal("WaitingManualFocus", mc.CurrentJobProgress.Status);

        Assert.True(mc.ConfirmManualFocusStep());
        var ev = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Completed", ev.Status);
    }
}
