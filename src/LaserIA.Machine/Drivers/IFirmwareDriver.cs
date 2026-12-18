using System.Globalization;
using LaserIA.Core.Settings;

namespace LaserIA.Machine.Drivers;

public enum MachineState
{
    Disconnected = 0,
    Connecting = 1,
    Idle = 2,
    Run = 3,
    Hold = 4,
    Door = 5,
    Home = 6,
    Alarm = 7,
    Check = 8,
    Jog = 9
}

public sealed record MachineTelemetry(
    bool IsConnected,
    MachineState State,
    string RawState,
    double WorkX,
    double WorkY,
    double WorkZ,
    double MachineX,
    double MachineY,
    double MachineZ,
    double FeedRate,
    double SpindlePower,
    int FeedOverridePct,
    int RapidOverridePct,
    int PowerOverridePct,
    string? AlarmMessage = null);

public interface IFirmwareDriver
{
    FirmwareKind Kind { get; }
    int RxBufferSize { get; }
    bool SupportsRealtimeStatusByte { get; }

    string BuildStatusQueryCommand();
    byte? StatusQueryRealtimeByte { get; }
    byte? PauseRealtimeByte { get; }
    byte? ResumeRealtimeByte { get; }
    byte? SoftResetRealtimeByte { get; }
    byte? JogCancelRealtimeByte { get; }

    string BuildHomeCommand();
    string BuildUnlockCommand();
    string BuildSetOriginCommand();
    string BuildLaserOffCommand();
    string BuildJogCommand(double dx, double dy, double dz, int feedMmMin);
    string BuildSettingsReadCommand();
    string BuildSettingWriteCommand(int number, double value);
    byte? GetOverrideByte(string target, int deltaOrReset);

    bool TryParseStatus(string line, ref MachineTelemetry current);
    bool IsAckOk(string line);
    bool IsErrorOrAlarm(string line, out string message);
}

public class GrblDriver : IFirmwareDriver
{
    private double _wcoX, _wcoY, _wcoZ;

    public virtual FirmwareKind Kind => FirmwareKind.Grbl;
    public virtual int RxBufferSize => 127;
    public virtual bool SupportsRealtimeStatusByte => true;

    public string BuildStatusQueryCommand() => "?";
    public byte? StatusQueryRealtimeByte => (byte)'?';
    public byte? PauseRealtimeByte => (byte)'!';
    public byte? ResumeRealtimeByte => (byte)'~';
    public byte? SoftResetRealtimeByte => 0x18;
    public byte? JogCancelRealtimeByte => 0x85;

    public virtual string BuildHomeCommand() => "$H";
    public virtual string BuildUnlockCommand() => "$X";
    public virtual string BuildSetOriginCommand() => "G92 X0 Y0 Z0";
    public virtual string BuildLaserOffCommand() => "M5 S0";
    public virtual string BuildSettingsReadCommand() => "$$";
    public virtual string BuildSettingWriteCommand(int number, double value) =>
        $"${number}={value.ToString("0.###", CultureInfo.InvariantCulture)}";

    public virtual string BuildJogCommand(double dx, double dy, double dz, int feedMmMin)
    {
        var parts = new List<string> { "$J=G91" };
        if (Math.Abs(dx) > 1e-4) parts.Add($"X{dx.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (Math.Abs(dy) > 1e-4) parts.Add($"Y{dy.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (Math.Abs(dz) > 1e-4) parts.Add($"Z{dz.ToString("0.###", CultureInfo.InvariantCulture)}");
        parts.Add($"F{Math.Clamp(feedMmMin, 10, 30000)}");
        return string.Join(' ', parts);
    }

    public virtual byte? GetOverrideByte(string target, int deltaOrReset)
    {
        return target.ToLowerInvariant() switch
        {
            "feed" => deltaOrReset switch
            {
                0 => 0x90,
                >= 10 => 0x91,
                <= -10 => 0x92,
                > 0 => 0x93,
                < 0 => 0x94
            },
            "power" or "spindle" => deltaOrReset switch
            {
                0 => 0x99,
                >= 10 => 0x9A,
                <= -10 => 0x9B,
                > 0 => 0x9C,
                < 0 => 0x9D
            },
            "rapid" => deltaOrReset switch
            {
                100 => 0x95,
                50 => 0x96,
                25 => 0x97,
                _ => 0x95
            },
            _ => null
        };
    }

    public virtual bool TryParseStatus(string line, ref MachineTelemetry current)
    {
        if (!line.StartsWith('<') || !line.EndsWith('>'))
            return false;

        var inner = line[1..^1];
        var parts = inner.Split('|');
        if (parts.Length == 0) return false;

        var rawState = parts[0];
        var state = ParseState(rawState);

        double mX = current.MachineX, mY = current.MachineY, mZ = current.MachineZ;
        double wX = current.WorkX, wY = current.WorkY, wZ = current.WorkZ;
        bool hasMPos = false, hasWPos = false;
        double feed = current.FeedRate, spindle = current.SpindlePower;
        int ovF = current.FeedOverridePct, ovR = current.RapidOverridePct, ovS = current.PowerOverridePct;

        for (int i = 1; i < parts.Length; i++)
        {
            var seg = parts[i];
            if (seg.StartsWith("MPos:", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseTriple(seg[5..], out mX, out mY, out mZ))
                    hasMPos = true;
            }
            else if (seg.StartsWith("WPos:", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseTriple(seg[5..], out wX, out wY, out wZ))
                    hasWPos = true;
            }
            else if (seg.StartsWith("WCO:", StringComparison.OrdinalIgnoreCase))
            {
                TryParseTriple(seg[4..], out _wcoX, out _wcoY, out _wcoZ);
            }
            else if (seg.StartsWith("FS:", StringComparison.OrdinalIgnoreCase))
            {
                var fs = seg[3..].Split(',');
                if (fs.Length >= 1) double.TryParse(fs[0], NumberStyles.Float, CultureInfo.InvariantCulture, out feed);
                if (fs.Length >= 2) double.TryParse(fs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out spindle);
            }
            else if (seg.StartsWith("F:", StringComparison.OrdinalIgnoreCase))
            {
                double.TryParse(seg[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out feed);
            }
            else if (seg.StartsWith("Ov:", StringComparison.OrdinalIgnoreCase))
            {
                var ov = seg[3..].Split(',');
                if (ov.Length >= 3)
                {
                    int.TryParse(ov[0], out ovF);
                    int.TryParse(ov[1], out ovR);
                    int.TryParse(ov[2], out ovS);
                }
            }
        }

        if (hasMPos && !hasWPos)
        {
            wX = mX - _wcoX;
            wY = mY - _wcoY;
            wZ = mZ - _wcoZ;
        }
        else if (hasWPos && !hasMPos)
        {
            mX = wX + _wcoX;
            mY = wY + _wcoY;
            mZ = wZ + _wcoZ;
        }

        current = current with
        {
            State = state,
            RawState = rawState,
            WorkX = wX,
            WorkY = wY,
            WorkZ = wZ,
            MachineX = mX,
            MachineY = mY,
            MachineZ = mZ,
            FeedRate = feed,
            SpindlePower = spindle,
            FeedOverridePct = ovF,
            RapidOverridePct = ovR,
            PowerOverridePct = ovS,
            AlarmMessage = state == MachineState.Alarm ? rawState : null
        };
        return true;
    }

    public virtual bool IsAckOk(string line) => string.Equals(line.Trim(), "ok", StringComparison.OrdinalIgnoreCase);

    public virtual bool IsErrorOrAlarm(string line, out string message)
    {
        var t = line.Trim();
        if (t.StartsWith("error:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("ALARM:", StringComparison.OrdinalIgnoreCase))
        {
            message = t;
            return true;
        }
        message = string.Empty;
        return false;
    }

    protected static MachineState ParseState(string raw)
    {
        var head = raw.Split(':')[0].Trim();
        return head.ToLowerInvariant() switch
        {
            "idle" => MachineState.Idle,
            "run" => MachineState.Run,
            "hold" => MachineState.Hold,
            "door" => MachineState.Door,
            "home" => MachineState.Home,
            "alarm" => MachineState.Alarm,
            "check" => MachineState.Check,
            "jog" => MachineState.Jog,
            _ => MachineState.Idle
        };
    }

    private static bool TryParseTriple(string text, out double a, out double b, out double c)
    {
        a = b = c = 0;
        var nums = text.Split(',');
        if (nums.Length < 2) return false;
        var okA = double.TryParse(nums[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a);
        var okB = double.TryParse(nums[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b);
        if (nums.Length >= 3)
            double.TryParse(nums[2], NumberStyles.Float, CultureInfo.InvariantCulture, out c);
        return okA && okB;
    }
}

public sealed class MarlinDriver : IFirmwareDriver
{
    public FirmwareKind Kind => FirmwareKind.Marlin;
    public int RxBufferSize => 63;
    public bool SupportsRealtimeStatusByte => false;

    public string BuildStatusQueryCommand() => "M114";
    public byte? StatusQueryRealtimeByte => null;
    public byte? PauseRealtimeByte => null;
    public byte? ResumeRealtimeByte => null;
    public byte? SoftResetRealtimeByte => null;
    public byte? JogCancelRealtimeByte => null;

    public string BuildHomeCommand() => "G28 X Y";
    public string BuildUnlockCommand() => "M999";
    public string BuildSetOriginCommand() => "G92 X0 Y0 Z0";
    public string BuildLaserOffCommand() => "M5";
    public string BuildSettingsReadCommand() => "M503";
    public string BuildSettingWriteCommand(int number, double value) => $"M92 X{value.ToString("0.###", CultureInfo.InvariantCulture)}";

    public string BuildJogCommand(double dx, double dy, double dz, int feedMmMin)
    {
        var parts = new List<string> { "G91\nG0" };
        if (Math.Abs(dx) > 1e-4) parts.Add($"X{dx.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (Math.Abs(dy) > 1e-4) parts.Add($"Y{dy.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (Math.Abs(dz) > 1e-4) parts.Add($"Z{dz.ToString("0.###", CultureInfo.InvariantCulture)}");
        parts.Add($"F{Math.Clamp(feedMmMin, 10, 30000)}\nG90");
        return string.Join(' ', parts);
    }

    public byte? GetOverrideByte(string target, int deltaOrReset) => null;

    public bool TryParseStatus(string line, ref MachineTelemetry current)
    {
        // Marlin M114 format: X:0.00 Y:0.00 Z:0.00 E:0.00
        if (!line.Contains("X:", StringComparison.OrdinalIgnoreCase) || !line.Contains("Y:", StringComparison.OrdinalIgnoreCase))
            return false;

        double x = current.WorkX, y = current.WorkY, z = current.WorkZ;
        foreach (var tok in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (tok.StartsWith("X:", StringComparison.OrdinalIgnoreCase)) double.TryParse(tok[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out x);
            else if (tok.StartsWith("Y:", StringComparison.OrdinalIgnoreCase)) double.TryParse(tok[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out y);
            else if (tok.StartsWith("Z:", StringComparison.OrdinalIgnoreCase)) double.TryParse(tok[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out z);
        }

        current = current with
        {
            State = MachineState.Idle,
            RawState = "Marlin Ready",
            WorkX = x, WorkY = y, WorkZ = z,
            MachineX = x, MachineY = y, MachineZ = z
        };
        return true;
    }

    public bool IsAckOk(string line) => line.Trim().StartsWith("ok", StringComparison.OrdinalIgnoreCase);

    public bool IsErrorOrAlarm(string line, out string message)
    {
        var t = line.Trim();
        if (t.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("!!", StringComparison.OrdinalIgnoreCase))
        {
            message = t;
            return true;
        }
        message = string.Empty;
        return false;
    }
}

public sealed class SmoothieDriver : GrblDriver
{
    public override FirmwareKind Kind => FirmwareKind.Smoothie;
    public override string BuildUnlockCommand() => "M999";
    public override string BuildSettingsReadCommand() => "config-get";
}

public sealed class VigoWorkDriver : GrblDriver
{
    public override FirmwareKind Kind => FirmwareKind.VigoWork;
}

public static class FirmwareDriverFactory
{
    public static IFirmwareDriver Create(FirmwareKind kind) => kind switch
    {
        FirmwareKind.Marlin => new MarlinDriver(),
        FirmwareKind.Smoothie => new SmoothieDriver(),
        FirmwareKind.VigoWork => new VigoWorkDriver(),
        _ => new GrblDriver()
    };
}
