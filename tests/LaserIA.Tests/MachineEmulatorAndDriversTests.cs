using System.Globalization;
using System.Text;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Drivers;
using LaserIA.Machine.Transports;
using Xunit;

namespace LaserIA.Tests;

public sealed class MachineEmulatorAndDriversTests
{
    [Fact]
    public async Task Emulator_BufferedAndSyncStreaming_AndSettings_ShouldWork()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);
        Assert.True(mc.IsConnected);

        var settings = await mc.ReadGrblSettingsAsync();
        Assert.True(settings.ContainsKey(101));
        Assert.Equal(80.0, settings[101], 1);

        await mc.WriteGrblSettingAsync(101, 123.45);
        var updated = mc.GetGrblSettingsSnapshot();
        Assert.Equal(123.45, updated[101], 2);

        await mc.JogAsync(5.0, 2.5, 0, 6000);
        await Task.Delay(250);
        await mc.QueryStatusAsync();
        await Task.Delay(80);
        Assert.True(mc.Telemetry.WorkX > 0.5);

        await mc.HomeAsync();
        await Task.Delay(80);
        await mc.QueryStatusAsync();
        await Task.Delay(80);
        Assert.Equal(0, mc.Telemetry.WorkX, 1);

        var lines = new[] { "G90", "G0 X10 Y10", "M3 S500 F6000", "G1 X20 Y10", "M5 S0" };
        await mc.StartStreamingAsync(lines, StreamingMode.Buffered);
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (mc.IsJobRunning && DateTime.UtcNow < timeout)
            await Task.Delay(40);
        Assert.False(mc.IsJobRunning);

        await mc.StartStreamingAsync(lines, StreamingMode.Synchronous);
        timeout = DateTime.UtcNow.AddSeconds(5);
        while (mc.IsJobRunning && DateTime.UtcNow < timeout)
            await Task.Delay(40);
        Assert.False(mc.IsJobRunning);

        await mc.EmergencyStopAsync();
        Assert.False(mc.IsJobRunning);
    }

    [Fact]
    public void Drivers_AndRotaryCalculator_ShouldFormatCorrectly()
    {
        var marlin = FirmwareDriverFactory.Create(FirmwareKind.Marlin);
        var t = new MachineTelemetry(true, MachineState.Disconnected, "", 0, 0, 0, 0, 0, 0, 0, 0, 100, 100, 100);
        Assert.True(marlin.TryParseStatus("X:12.50 Y:34.25 Z:1.00 E:0.00", ref t));
        Assert.Equal(12.5, t.WorkX, 2);
        Assert.Equal(34.25, t.WorkY, 2);

        var smoothie = FirmwareDriverFactory.Create(FirmwareKind.Smoothie);
        Assert.Equal("M999", smoothie.BuildUnlockCommand());

        var vigo = FirmwareDriverFactory.Create(FirmwareKind.VigoWork);
        Assert.Equal("$H", vigo.BuildHomeCommand());

        var roller = RotaryCalculator.Calculate(RotaryMechanism.Roller, 80, 20, 3200, 1.0, 80.0);
        Assert.Equal(Math.Round(3200 / (Math.PI * 20), 3), roller.RecommendedYStepsPerMm, 2);
        Assert.Contains("G0 Y", roller.Test360GCode);

        var chuck = RotaryCalculator.Calculate(RotaryMechanism.Chuck, 80, 20, 3200, 1.0, 80.0);
        Assert.Equal(Math.Round(3200 / (Math.PI * 80), 3), chuck.RecommendedYStepsPerMm, 2);
    }

    [Fact]
    public async Task RunFramingAsync_StreamsWithFlowControl_AndCancelsPreviousFraming()
    {
        await using var mc = new MachineController();
        await mc.ConnectAsync(new VirtualGrblEmulatorTransport(), FirmwareKind.Grbl);

        // Build a 48-point circular framing G-code centered around (50, 50)
        var sb = new StringBuilder();
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        sb.AppendLine("F12000");
        double cx = 50, cy = 50, r = 15;
        for (int i = 0; i < 48; i++)
        {
            double a = (2 * Math.PI * i) / 48;
            double x = cx + r * Math.Cos(a);
            double y = cy + r * Math.Sin(a);
            if (i == 0)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", x, y));
                sb.AppendLine("M3 S15");
            }
            else
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", x, y));
            }
        }
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", cx + r, cy));
        sb.AppendLine("M5 S0");

        await mc.RunFramingAsync(sb.ToString());
        await Task.Delay(80);
        await mc.QueryStatusAsync();
        await Task.Delay(60);
        Assert.InRange(mc.Telemetry.WorkX, cx + r - 1.5, cx + r + 1.5);
        Assert.InRange(mc.Telemetry.WorkY, cy - 1.5, cy + 1.5);

        // Start a slow framing at X10 Y10..X20 Y20, then immediately supersede with a new framing at X150 Y150
        var slowOldFraming = "G90\nG21\nM5 S0\nF200\nG0 X10 Y10\nM3 S10\nG1 X40 Y40\nG1 X10 Y40\nG1 X10 Y10\nM5 S0";
        var newTargetFraming = "G90\nG21\nM5 S0\nF15000\nG0 X150 Y150\nM3 S10\nG1 X160 Y150\nG1 X160 Y160\nG1 X150 Y160\nG1 X150 Y150\nM5 S0";

        await mc.StartFramingAsync(slowOldFraming);
        await Task.Delay(40);
        await mc.RunFramingAsync(newTargetFraming);
        await Task.Delay(120);
        await mc.QueryStatusAsync();
        await Task.Delay(60);

        Assert.InRange(mc.Telemetry.WorkX, 149.0, 151.0);
        Assert.InRange(mc.Telemetry.WorkY, 149.0, 151.0);
    }
}
