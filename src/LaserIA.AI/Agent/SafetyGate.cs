using System.Globalization;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Vector;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;
using LaserIA.Machine.Controller;

namespace LaserIA.AI.Agent;

public enum PhysicalActionType
{
    Framing = 0,
    StartJob = 1,
    MachineAction = 2,
    JobControl = 3,
    UpdateGrblSetting = 4,
    ResumeJob = 5,
    StartEsp32SdJob = 6
}

public enum MachineQuickAction
{
    Home = 0,
    Unlock = 1,
    GoOrigin = 2,
    GoCenter = 3,
    SetOriginZero = 4,
    Jog = 5
}

public enum JobControlKind
{
    Pause = 0,
    Resume = 1,
    Abort = 2
}

public sealed class PendingSafetyAction
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public PhysicalActionType Type { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public List<string> Warnings { get; init; } = new();

    // Framing
    public FramingMode FramingMode { get; init; } = FramingMode.BoundingBox;
    public int FramingSpeed { get; init; } = 2400;
    public int FramingPowerS { get; init; } = 10;
    public int FramingLoops { get; init; } = 1;

    // Machine action
    public MachineQuickAction MachineAction { get; init; } = MachineQuickAction.GoOrigin;
    public double JogDx { get; init; }
    public double JogDy { get; init; }
    public double JogDz { get; init; }
    public int JogFeed { get; init; } = 2000;

    // Job control
    public JobControlKind JobControl { get; init; }

    // GRBL Setting
    public int SettingNumber { get; init; }
    public double SettingValue { get; init; }

    // Resume checkpoint
    public int ResumeFromLine { get; init; } = 1;
    public List<string>? ResumeLines { get; init; }
    public string? ResumeJobName { get; init; }
    public double ResumeEstimatedSeconds { get; init; }
    public string? SdFileName { get; init; }
}

public sealed record SafetyExecutionResult(bool Success, string Message, PhysicalActionType ActionType);

public sealed class SafetyGate
{
    public PendingSafetyAction CreateFramingAction(
        IWorkspaceContext ws,
        string? mode,
        int? speedMmMin,
        int? guidePowerS,
        int? loops)
    {
        var snap = ws.GetSnapshotInfo();
        var mp = ws.Settings.Machine;
        var fMode = mode?.Trim().ToLowerInvariant() switch
        {
            "rubberband" or "contour" or "contorno" => FramingMode.RubberBand,
            "rotarycenterline" or "centerline" or "linha-central" => FramingMode.RotaryCenterline,
            _ => FramingMode.BoundingBox
        };

        int speed = Math.Clamp(speedMmMin ?? mp.DefaultFramingSpeed, 100, 15000);
        int safeS = FramingGenerator.ClampSafeGuidePowerS(guidePowerS ?? mp.DefaultFramingPowerS, mp.MaxPwm);
        int loopCount = Math.Clamp(loops ?? mp.DefaultFramingLoops, 1, 10);

        var warnings = new List<string>();
        string summary;

        if (!snap.HasJob || !snap.DrawingBounds.IsValid)
        {
            summary = "Não há trabalho válido carregado na mesa para enquadrar.";
            warnings.Add("Nenhum G-code válido carregado.");
        }
        else
        {
            var b = snap.DrawingBounds;
            summary = string.Format(
                CultureInfo.InvariantCulture,
                "Movimentar laser em {0} ({1} volta(s)) a {2} mm/min com mira fraca S{3}. Área: X[{4:0.1}..{5:0.1}] Y[{6:0.1}..{7:0.1}] ({8:0.1} x {9:0.1} mm).",
                fMode == FramingMode.RubberBand ? "Contorno Real" : "Retângulo Envolvente",
                loopCount, speed, safeS, b.MinX, b.MaxX, b.MinY, b.MaxY, b.Width, b.Height);
            AppendBedWarnings(ws, warnings);
        }

        if (!ws.Machine.IsConnected)
            warnings.Add("A máquina não está conectada (conecte USB/Wi-Fi ou o Emulador).");

        return new PendingSafetyAction
        {
            Type = PhysicalActionType.Framing,
            Title = "Confirmar: Mostrar Área na Mesa (Framing)",
            Summary = summary,
            Warnings = warnings,
            FramingMode = fMode,
            FramingSpeed = speed,
            FramingPowerS = safeS,
            FramingLoops = loopCount
        };
    }

    public PendingSafetyAction CreateStartJobAction(IWorkspaceContext ws)
    {
        var snap = ws.GetSnapshotInfo();
        var warnings = new List<string>();
        string summary;

        if (!snap.HasJob || snap.LineCount == 0)
        {
            summary = "Não há trabalho carregado para iniciar.";
            warnings.Add("Nenhum G-code gerado na mesa.");
        }
        else
        {
            var b = snap.DrawingBounds.IsValid ? snap.DrawingBounds : snap.TotalBounds;
            string cutInfo = snap.CutAround.Enabled
                ? string.Format(CultureInfo.InvariantCulture, "Ordem: 1) Gravação -> 2) Corte em volta ({0}, margem {1:0.#} mm, {2} mm/min, {3}%, {4}x).",
                    snap.CutAround.Shape, snap.CutAround.MarginMm, snap.CutAround.SpeedMmMin, snap.CutAround.PowerPercent, snap.CutAround.Passes)
                : "Execução direta do trabalho carregado.";

            summary = string.Format(
                CultureInfo.InvariantCulture,
                "Iniciar execução real na máquina ({0} linhas, tempo est. {1}). {2} Área: {3:0.1} x {4:0.1} mm.",
                snap.LineCount,
                snap.EstimatedDuration.ToString(@"mm\:ss"),
                cutInfo,
                b.Width, b.Height);

            AppendBedWarnings(ws, warnings);

            if (snap.CutAround.Enabled && !snap.CutAround.AirAssist)
                warnings.Add("Air Assist está desligado no CutAround (pode causar fumaça ou marcação na borda).");

            var matCheck = MaterialPhysicsGuard.Evaluate(ws.Document.JobName, ws.Settings.Machine.LaserType);
            if (matCheck.Verdict == MaterialSafetyVerdict.BlockedToxic)
                warnings.Insert(0, $"BLOQUEADO ({matCheck.DetectedMaterial}): {matCheck.Reason}");
            else if (matCheck.Verdict == MaterialSafetyVerdict.RequiresSurfacePrep)
                warnings.Add($"PREPARO OBRIGATÓRIO ({matCheck.DetectedMaterial}): {matCheck.RecommendedAction}");
        }

        if (!ws.Machine.IsConnected)
            warnings.Add("A máquina está desconectada.");
        else if (!ws.Machine.CanStartJob)
            warnings.Add($"Estado atual da máquina ({ws.Machine.Telemetry.RawState}) não permite iniciar agora.");

        return new PendingSafetyAction
        {
            Type = PhysicalActionType.StartJob,
            Title = "Confirmar: Iniciar Gravação / Corte na Máquina",
            Summary = summary,
            Warnings = warnings
        };
    }

    public PendingSafetyAction CreateMachineAction(
        IWorkspaceContext ws,
        MachineQuickAction action,
        double dx = 0, double dy = 0, double dz = 0, int feed = 2000)
    {
        var warnings = new List<string>();
        if (!ws.Machine.IsConnected)
            warnings.Add("A máquina não está conectada.");

        string desc = action switch
        {
            MachineQuickAction.Home => "Executar Homing ($H) para buscar os sensores de origem.",
            MachineQuickAction.Unlock => "Desbloquear alarme do firmware ($X).",
            MachineQuickAction.GoCenter => "Mover cabeçote (laser desligado) para o centro do trabalho atual.",
            MachineQuickAction.SetOriginZero => "Definir a posição atual como origem de trabalho X0 Y0 Z0 (G92 X0 Y0 Z0).",
            MachineQuickAction.Jog => string.Format(CultureInfo.InvariantCulture, "Deslocar cabeçote (Jog relativo) dX={0:0.##} dY={1:0.##} dZ={2:0.##} mm a {3} mm/min.", dx, dy, dz, feed),
            _ => "Mover cabeçote (laser desligado) para a origem X0 Y0."
        };

        return new PendingSafetyAction
        {
            Type = PhysicalActionType.MachineAction,
            Title = "Confirmar: Comando Físico na Máquina",
            Summary = desc,
            Warnings = warnings,
            MachineAction = action,
            JogDx = dx,
            JogDy = dy,
            JogDz = dz,
            JogFeed = Math.Clamp(feed, 50, 15000)
        };
    }

    public PendingSafetyAction CreateJobControlAction(IWorkspaceContext ws, JobControlKind kind)
    {
        var warnings = new List<string>();
        if (!ws.Machine.IsConnected) warnings.Add("Máquina desconectada.");
        string desc = kind switch
        {
            JobControlKind.Pause => "Pausar imediatamente o trabalho em andamento (Feed Hold '!').",
            JobControlKind.Resume => "Retomar o trabalho pausado (Cycle Start '~').",
            _ => "ABORTAR imediatamente o trabalho em execução e desligar o laser (M5 + Reset)."
        };

        return new PendingSafetyAction
        {
            Type = PhysicalActionType.JobControl,
            Title = $"Confirmar: {kind}",
            Summary = desc,
            Warnings = warnings,
            JobControl = kind
        };
    }

    public PendingSafetyAction CreateUpdateSettingAction(IWorkspaceContext ws, int settingNumber, double value)
    {
        var warnings = new List<string>();
        if (!ws.Machine.IsConnected) warnings.Add("Máquina desconectada.");

        return new PendingSafetyAction
        {
            Type = PhysicalActionType.UpdateGrblSetting,
            Title = $"Confirmar: Gravar Parâmetro ${settingNumber}={value.ToString("0.###", CultureInfo.InvariantCulture)}",
            Summary = $"Enviar comando de gravação na EEPROM da controladora: ${settingNumber}={value.ToString("0.###", CultureInfo.InvariantCulture)}.",
            Warnings = warnings,
            SettingNumber = settingNumber,
            SettingValue = value
        };
    }

    public PendingSafetyAction CreateResumeJobAction(IWorkspaceContext ws, JobCheckpoint? cp, int? fromLine = null)
    {
        var warnings = new List<string>();
        if (!ws.Machine.IsConnected) warnings.Add("Máquina desconectada.");
        if (cp == null || cp.Lines.Count == 0)
        {
            warnings.Add("Nenhum trabalho interrompido salvo para retomar.");
            return new PendingSafetyAction
            {
                Type = PhysicalActionType.ResumeJob,
                Title = "Confirmar: Retomar Trabalho",
                Summary = "Nenhum checkpoint encontrado.",
                Warnings = warnings
            };
        }

        int lineNum = Math.Clamp(fromLine ?? Math.Max(1, cp.LastCompletedLine + 1), 1, cp.Lines.Count);
        if (!ws.Machine.CanStartJob)
            warnings.Add($"Estado atual da máquina ({ws.Machine.Telemetry.RawState}) não permite iniciar agora.");

        return new PendingSafetyAction
        {
            Type = PhysicalActionType.ResumeJob,
            Title = $"Confirmar: Retomar '{cp.JobName}' da linha {lineNum}/{cp.Lines.Count}",
            Summary = $"O LaserIA reconstruirá posição X/Y, velocidade e Air Assist e retomará '{cp.JobName}' a partir da linha {lineNum} de {cp.Lines.Count}.",
            Warnings = warnings,
            ResumeFromLine = lineNum,
            ResumeLines = new List<string>(cp.Lines),
            ResumeJobName = cp.JobName,
            ResumeEstimatedSeconds = cp.EstimatedSeconds
        };
    }

    public async Task<SafetyExecutionResult> ExecuteConfirmedAsync(PendingSafetyAction action, IWorkspaceContext ws, CancellationToken ct = default)
    {
        if (!ws.Machine.IsConnected)
            return new(false, "Máquina desconectada. Conecte o laser (ou o Emulador GRBL) antes de executar.", action.Type);

        switch (action.Type)
        {
            case PhysicalActionType.Framing:
            {
                if (ws.Document.IsEmpty)
                    return new(false, "Nenhum trabalho carregado para mostrar área.", action.Type);

                var framingGCode = FramingGenerator.GenerateFramingGCode(
                    ws.Document, action.FramingMode, action.FramingSpeed, action.FramingPowerS, ws.Settings.Machine.MaxPwm, action.FramingLoops,
                    ws.Machine.Telemetry.WorkX, ws.Machine.Telemetry.WorkY);
                await ws.Machine.StartFramingAsync(framingGCode, ct);
                return new(true, "Enquadramento (framing) iniciado na máquina.", action.Type);
            }

            case PhysicalActionType.StartJob:
            {
                if (ws.Document.IsEmpty)
                    return new(false, "Nenhum trabalho carregado.", action.Type);
                var guard = MaterialPhysicsGuard.Evaluate(ws.Document.JobName, ws.Settings.Machine.LaserType);
                if (guard.Verdict == MaterialSafetyVerdict.BlockedToxic)
                    return new(false, $"BLOQUEADO PELO ESCUDO FÍSICO: {guard.DetectedMaterial} — {guard.Reason}", action.Type);
                if (!ws.Machine.CanStartJob)
                    return new(false, $"Máquina ocupada ou em alarme ({ws.Machine.Telemetry.RawState}).", action.Type);

                await ws.Machine.StartStreamingAsync(
                    ws.Document.GetExecutableLines(),
                    StreamingMode.Buffered,
                    ct,
                    returnToOriginOnComplete: ws.Settings.Machine.ReturnToOriginOnJobComplete,
                    returnX: ws.Settings.Machine.ReturnOriginXMm,
                    returnY: ws.Settings.Machine.ReturnOriginYMm,
                    jobName: ws.Document.JobName,
                    estimatedDuration: ws.Document.EstimatedDuration,
                    exhaustPostJobSeconds: ws.Settings.Machine.ExhaustPostJobSeconds,
                    exhaustOnCmd: ws.Settings.Machine.ExhaustOnCommand,
                    exhaustOffCmd: ws.Settings.Machine.ExhaustOffCommand);
                return new(true, "Trabalho iniciado na máquina!", action.Type);
            }

            case PhysicalActionType.MachineAction:
            {
                switch (action.MachineAction)
                {
                    case MachineQuickAction.Home:
                        await ws.Machine.HomeAsync(ct);
                        return new(true, "Homing ($H) enviado.", action.Type);
                    case MachineQuickAction.Unlock:
                        await ws.Machine.UnlockAsync(ct);
                        return new(true, "Unlock ($X) enviado.", action.Type);
                    case MachineQuickAction.SetOriginZero:
                        await ws.Machine.SetOriginZeroAsync(ct);
                        return new(true, "Origem definida em X0 Y0 Z0 (G92).", action.Type);
                    case MachineQuickAction.GoCenter:
                    {
                        var b = ws.Document.DrawingBounds;
                        if (!b.IsValid) return new(false, "Sem trabalho carregado para ir ao centro.", action.Type);
                        await ws.Machine.SendImmediateCommandAsync(
                            string.Format(CultureInfo.InvariantCulture, "G90\nM5 S0\nG0 X{0:0.###} Y{1:0.###}", b.CenterX, b.CenterY), ct);
                        return new(true, $"Cabeçote movido para o centro ({b.CenterX:0.1}, {b.CenterY:0.1}).", action.Type);
                    }
                    case MachineQuickAction.Jog:
                        await ws.Machine.JogAsync(action.JogDx, action.JogDy, action.JogDz, action.JogFeed, ct);
                        return new(true, "Jog executado.", action.Type);
                    default:
                        await ws.Machine.SendImmediateCommandAsync("G90\nM5 S0\nG0 X0 Y0", ct);
                        return new(true, "Cabeçote movido para origem X0 Y0.", action.Type);
                }
            }

            case PhysicalActionType.JobControl:
            {
                switch (action.JobControl)
                {
                    case JobControlKind.Pause:
                        await ws.Machine.PauseJobAsync();
                        return new(true, "Trabalho pausado (!).", action.Type);
                    case JobControlKind.Resume:
                        await ws.Machine.ResumeJobAsync();
                        return new(true, "Trabalho retomado (~).", action.Type);
                    default:
                        await ws.Machine.EmergencyStopAsync();
                        return new(true, "Trabalho abortado e laser desligado (M5 + Reset).", action.Type);
                }
            }

            case PhysicalActionType.UpdateGrblSetting:
                await ws.Machine.WriteGrblSettingAsync(action.SettingNumber, action.SettingValue, ct);
                return new(true, $"Parâmetro ${action.SettingNumber}={action.SettingValue.ToString("0.###", CultureInfo.InvariantCulture)} gravado.", action.Type);

            case PhysicalActionType.ResumeJob:
            {
                if (action.ResumeLines == null || action.ResumeLines.Count == 0)
                    return new(false, "Nenhum trabalho salvo para retomar.", action.Type);
                if (!ws.Machine.CanStartJob)
                    return new(false, $"Máquina ocupada ou em alarme ({ws.Machine.Telemetry.RawState}).", action.Type);

                await ws.Machine.StartStreamingAsync(
                    action.ResumeLines,
                    StreamingMode.Buffered,
                    ct,
                    returnToOriginOnComplete: ws.Settings.Machine.ReturnToOriginOnJobComplete,
                    returnX: ws.Settings.Machine.ReturnOriginXMm,
                    returnY: ws.Settings.Machine.ReturnOriginYMm,
                    jobName: action.ResumeJobName ?? "Trabalho Retomado",
                    estimatedDuration: TimeSpan.FromSeconds(Math.Max(0, action.ResumeEstimatedSeconds)),
                    startFromLine: action.ResumeFromLine,
                    exhaustPostJobSeconds: ws.Settings.Machine.ExhaustPostJobSeconds,
                    exhaustOnCmd: ws.Settings.Machine.ExhaustOnCommand,
                    exhaustOffCmd: ws.Settings.Machine.ExhaustOffCommand);
                return new(true, $"Trabalho retomado a partir da linha {action.ResumeFromLine}/{action.ResumeLines.Count}!", action.Type);
            }

            default:
                return new(false, "Tipo de ação desconhecido.", action.Type);
        }
    }

    private static void AppendBedWarnings(IWorkspaceContext ws, List<string> warnings)
    {
        var b = ws.Document.DrawingBounds.IsValid ? ws.Document.DrawingBounds : ws.Document.TotalBounds;
        if (!b.IsValid) return;

        double bedW = ws.Settings.Machine.BedWidthMm;
        double bedH = ws.Settings.Machine.BedHeightMm;
        if (b.MinX < -0.05 || b.MaxX > bedW + 0.05 || b.MinY < -0.05 || b.MaxY > bedH + 0.05)
        {
            warnings.Add(string.Format(
                CultureInfo.InvariantCulture,
                "ATENÇÃO: O trabalho X[{0:0.1}..{1:0.1}] Y[{2:0.1}..{3:0.1}] ultrapassa a mesa (0..{4:0} x 0..{5:0} mm).",
                b.MinX, b.MaxX, b.MinY, b.MaxY, bedW, bedH));
        }
    }
}
