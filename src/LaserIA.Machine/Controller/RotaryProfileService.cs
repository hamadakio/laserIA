using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;
using LaserIA.Core.Settings;

namespace LaserIA.Machine.Controller;

public sealed record RotaryProfileSwitchResult(
    bool Success,
    bool IsRotaryActive,
    string Message,
    Dictionary<int, double> AppliedParams,
    Dictionary<int, double> BackupFlatParams);

public sealed class RotaryProfileService
{
    private static readonly int[] TrackedGrblParams = { 20, 21, 22, 101, 111, 121 };

    public async Task<RotaryProfileSwitchResult> ActivateRotaryProfileAsync(
        MachineController machine,
        RotaryProfileSettings cfg,
        CancellationToken ct = default)
    {
        if (!machine.IsConnected)
            return new(false, cfg.IsRotaryActive, "Máquina desconectada.", new(), new(cfg.BackupFlatGrblParams));

        cfg.ValidateAndClamp();

        // Only snapshot flat-bed parameters when transitioning from Flat -> Rotary
        if (!cfg.IsRotaryActive || cfg.BackupFlatGrblParams.Count == 0)
        {
            var current = await machine.ReadGrblSettingsAsync(ct);
            var backup = new Dictionary<int, double>();
            foreach (var key in TrackedGrblParams)
            {
                if (current.TryGetValue(key, out var val))
                    backup[key] = val;
            }
            if (backup.Count > 0)
                cfg.BackupFlatGrblParams = backup;
        }

        var applied = new Dictionary<int, double>
        {
            [111] = cfg.RotaryMaxSpeedMmMin,
            [121] = cfg.RotaryAccelMmSec2
        };

        if (cfg.DisableHomingAndSoftLimits)
        {
            applied[20] = 0;
            applied[22] = 0;
        }

        if (!cfg.UseFourthAxisA)
        {
            applied[101] = Math.Round(cfg.StepsPerMmRotary, 3);
        }

        foreach (var kv in applied.OrderBy(k => k.Key))
            await machine.WriteGrblSettingAsync(kv.Key, kv.Value, ct);

        cfg.IsRotaryActive = true;
        return new(
            true,
            true,
            cfg.UseFourthAxisA
                ? "Perfil Rotativo (4º eixo A) ativado com limites seguros e backup salvo."
                : $"Perfil Rotativo ativado ($101={cfg.StepsPerMmRotary:0.###}, $111={cfg.RotaryMaxSpeedMmMin}, $121={cfg.RotaryAccelMmSec2}).",
            applied,
            new(cfg.BackupFlatGrblParams));
    }

    public async Task<RotaryProfileSwitchResult> RestoreFlatProfileAsync(
        MachineController machine,
        RotaryProfileSettings cfg,
        CancellationToken ct = default)
    {
        if (!machine.IsConnected)
            return new(false, cfg.IsRotaryActive, "Máquina desconectada.", new(), new(cfg.BackupFlatGrblParams));

        var restored = new Dictionary<int, double>();
        foreach (var kv in cfg.BackupFlatGrblParams.OrderBy(k => k.Key))
        {
            await machine.WriteGrblSettingAsync(kv.Key, kv.Value, ct);
            restored[kv.Key] = kv.Value;
        }

        cfg.IsRotaryActive = false;
        return new(
            true,
            false,
            restored.Count > 0
                ? $"Perfil Mesa Plana restaurado ({restored.Count} parâmetros $$ revertidos)."
                : "Perfil Mesa Plana selecionado (nenhum backup $$ anterior encontrado).",
            restored,
            new(cfg.BackupFlatGrblParams));
    }

    public static string TranslateGCodeToFourthAxisA(
        IEnumerable<GCodeCommand> commands,
        double referenceDiameterMm,
        bool inDegrees = true)
    {
        double circ = Math.PI * Math.Clamp(referenceDiameterMm, 5.0, 500.0);
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA 4th Axis A ({0}, D={1:0.##}mm, C={2:0.##}mm) ===",
            inDegrees ? "Degrees" : "mm", referenceDiameterMm, circ));

        foreach (var cmd in commands)
        {
            if (cmd.IsEmpty)
            {
                if (!string.IsNullOrWhiteSpace(cmd.RawLine))
                    sb.AppendLine(cmd.RawLine.Trim());
                continue;
            }

            if (!cmd.Y.HasValue)
            {
                sb.AppendLine(cmd.FormatCommand());
                continue;
            }

            double aVal = inDegrees ? (cmd.Y.Value / circ) * 360.0 : cmd.Y.Value;
            var lineSb = new StringBuilder();
            if (cmd.G.HasValue) lineSb.Append('G').Append(cmd.G.Value).Append(' ');
            if (cmd.M.HasValue) lineSb.Append('M').Append(cmd.M.Value).Append(' ');
            if (cmd.X.HasValue) lineSb.Append('X').Append(cmd.X.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
            lineSb.Append('A').Append(aVal.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
            if (cmd.Z.HasValue) lineSb.Append('Z').Append(cmd.Z.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
            if (cmd.F.HasValue) lineSb.Append('F').Append(cmd.F.Value.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');
            if (cmd.S.HasValue) lineSb.Append('S').Append(cmd.S.Value.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ');
            sb.AppendLine(lineSb.ToString().TrimEnd());
        }

        return sb.ToString();
    }

    public static string TranslateDocumentToFourthAxisA(
        GCodeDocument doc,
        double referenceDiameterMm,
        bool inDegrees = true) =>
        TranslateGCodeToFourthAxisA(doc.Commands, referenceDiameterMm, inDegrees);
}
