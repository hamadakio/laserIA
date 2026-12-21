using System.Globalization;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Services;

namespace LaserIA.Server.Endpoints;

internal static class MachineRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/machine/ports", (AppSettings settings) => Results.Ok(new
        {
            ports = SerialTransport.ListAvailablePorts(),
            firmwares = Enum.GetNames<FirmwareKind>(),
            lastPort = settings.LastConnectionPort,
            lastBaud = settings.LastBaudRate,
            defaultFirmware = settings.Machine.Firmware.ToString()
        }));

        app.MapGet("/api/machine/status", (MachineController mc) => Results.Ok(new
        {
            connected = mc.IsConnected,
            transport = mc.ActiveTransportName,
            telemetry = mc.Telemetry,
            progress = mc.CurrentJobProgress,
            console = mc.GetConsoleSnapshot(),
            grblSettings = mc.GetGrblSettingsSnapshot()
        }));

        app.MapPost("/api/machine/connect", async (ApiRoutes.ConnectRequestDto dto, MachineController mc, AppSettings settings) =>
        {
            try
            {
                IMachineTransport transport = dto.Mode?.ToLowerInvariant() switch
                {
                    "serial" => new SerialTransport(dto.PortOrHost ?? "COM3", dto.BaudRate > 0 ? dto.BaudRate : 115200),
                    "telnet" => new TelnetTransport(dto.PortOrHost ?? "192.168.4.1", dto.Port > 0 ? dto.Port : 23),
                    "websocket" or "esp8266" => new Esp8266WebSocketTransport(dto.PortOrHost ?? "192.168.4.1"),
                    _ => new VirtualGrblEmulatorTransport()
                };

                var fw = Enum.TryParse<FirmwareKind>(dto.Firmware, true, out var parsedFw) ? parsedFw : settings.Machine.Firmware;
                await mc.ConnectAsync(transport, fw);
                settings.LastConnectionPort = dto.PortOrHost ?? "EMULATOR";
                if (dto.BaudRate > 0) settings.LastBaudRate = dto.BaudRate;
                settings.Save();
                return Results.Ok(new { ok = true, transport = mc.ActiveTransportName });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, error = ex.Message });
            }
        });

        app.MapPost("/api/machine/disconnect", async (MachineController mc) =>
        {
            await mc.DisconnectAsync();
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/jog", async (ApiRoutes.JogDto dto, MachineController mc) =>
        {
            await mc.JogAsync(dto.Dx, dto.Dy, dto.Dz, dto.Feed > 0 ? dto.Feed : 2000);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/command", async (ApiRoutes.RawCommandDto dto, MachineController mc) =>
        {
            await mc.SendImmediateCommandAsync(dto.Command);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/action/{action}", async (string action, WorkspaceStateService ws) =>
        {
            await ExecuteMachineActionAsync(action, ws);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/machine/override", async (ApiRoutes.OverrideDto dto, MachineController mc) =>
        {
            await mc.SendOverrideAsync(dto.Target, dto.Delta);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/machine/grbl-settings", async (MachineController mc) =>
            Results.Ok(await mc.ReadGrblSettingsAsync()));

        app.MapPost("/api/machine/grbl-settings", async (ApiRoutes.GrblSettingWriteDto dto, MachineController mc) =>
        {
            await mc.WriteGrblSettingAsync(dto.Key, dto.Value);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/machine/wifi-scan", async (CancellationToken ct) =>
            Results.Ok(await WifiDiscoveryService.ScanLocalNetworkAsync(ct)));

        app.MapPost("/api/machine/rotary-calc", (ApiRoutes.RotaryCalcDto dto, MachineController mc) =>
        {
            var settings = mc.GetGrblSettingsSnapshot();
            double orig101 = settings.TryGetValue(101, out var v) ? v : 80.0;
            return Results.Ok(RotaryCalculator.Calculate(dto.Mechanism, dto.ObjectDiameterMm, dto.RollerDiameterMm, dto.MotorStepsPerRev, dto.GearRatio, orig101));
        });

        // ==================== RECOVERY & JOB HISTORY ====================
        app.MapGet("/api/machine/recovery", (JobRecoveryService recovery) =>
        {
            var cp = recovery.LoadCheckpoint();
            if (cp == null) return Results.Ok(new { hasCheckpoint = false, canResume = false });
            return Results.Ok(new
            {
                hasCheckpoint = true,
                canResume = cp.CanResume,
                jobName = cp.JobName,
                savedUtc = cp.SavedUtc,
                lastCompletedLine = cp.LastCompletedLine,
                totalLines = cp.TotalLines,
                status = cp.Status,
                nextLine = Math.Clamp(cp.LastCompletedLine + 1, 1, Math.Max(1, cp.TotalLines))
            });
        });

        app.MapPost("/api/machine/resume-checkpoint", async (ApiRoutes.ResumeCheckpointDto dto, JobRecoveryService recovery, WorkspaceStateService ws) =>
        {
            var cp = recovery.LoadCheckpoint();
            if (cp == null || cp.Lines.Count == 0)
                return Results.BadRequest(new { ok = false, error = "Nenhum trabalho salvo para retomar." });
            if (!ws.Machine.IsConnected)
                return Results.BadRequest(new { ok = false, error = "Máquina desconectada." });
            if (!ws.Machine.CanStartJob)
                return Results.BadRequest(new { ok = false, error = $"Máquina ocupada ({ws.Machine.Telemetry.RawState})." });

            int fromLine = Math.Clamp(dto.FromLine ?? (cp.LastCompletedLine + 1), 1, cp.Lines.Count);
            await ws.Machine.StartStreamingAsync(
                cp.Lines,
                StreamingMode.Buffered,
                CancellationToken.None,
                returnToOriginOnComplete: ws.Settings.Machine.ReturnToOriginOnJobComplete,
                returnX: ws.Settings.Machine.ReturnOriginXMm,
                returnY: ws.Settings.Machine.ReturnOriginYMm,
                jobName: cp.JobName,
                estimatedDuration: TimeSpan.FromSeconds(Math.Max(0, cp.EstimatedSeconds)),
                startFromLine: fromLine,
                exhaustPostJobSeconds: ws.Settings.Machine.ExhaustPostJobSeconds,
                exhaustOnCmd: ws.Settings.Machine.ExhaustOnCommand,
                exhaustOffCmd: ws.Settings.Machine.ExhaustOffCommand);
            return Results.Ok(new { ok = true, fromLine, totalLines = cp.Lines.Count });
        });

        app.MapDelete("/api/machine/recovery", (JobRecoveryService recovery) =>
        {
            recovery.Clear();
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/history", (int? limit, JobHistoryService history) => Results.Ok(new
        {
            stats = history.GetStats(),
            items = history.GetAll(limit ?? 50)
        }));

        app.MapDelete("/api/history/{id}", (string id, JobHistoryService history) =>
            Results.Ok(new { ok = true, deleted = history.Delete(id) }));

        app.MapDelete("/api/history", (JobHistoryService history) =>
        {
            history.Clear();
            return Results.Ok(new { ok = true });
        });
    }

    internal static async Task ExecuteMachineActionAsync(string action, WorkspaceStateService ws)
    {
        switch (action.ToLowerInvariant())
        {
            case "home": await ws.Machine.HomeAsync(); break;
            case "unlock": await ws.Machine.UnlockAsync(); break;
            case "origin": await ws.Machine.SetOriginZeroAsync(); break;
            case "goorigin": await ws.Machine.SendImmediateCommandAsync("G90\nM5 S0\nG0 X0 Y0"); break;
            case "gocenter":
            {
                var b = ws.Document.DrawingBounds;
                if (b.IsValid)
                    await ws.Machine.SendImmediateCommandAsync($"G90\nM5 S0\nG0 X{b.CenterX.ToString("0.###", CultureInfo.InvariantCulture)} Y{b.CenterY.ToString("0.###", CultureInfo.InvariantCulture)}");
                break;
            }
            case "framing":
            {
                var autoMode = ws.Document.HasCutAround &&
                    ws.Document.CutAroundConfig.Shape is CutAroundShape.Circle or CutAroundShape.Ellipse or CutAroundShape.Contour
                    ? FramingMode.RubberBand
                    : FramingMode.BoundingBox;
                var f = FramingGenerator.GenerateFramingGCode(
                    ws.Document, autoMode,
                    ws.Settings.Machine.DefaultFramingSpeed,
                    ws.Settings.Machine.DefaultFramingPowerS,
                    ws.Settings.Machine.MaxPwm,
                    1,
                    ws.Machine.Telemetry.WorkX,
                    ws.Machine.Telemetry.WorkY);
                await ws.Machine.StartFramingAsync(f);
                break;
            }
            case "framing-box":
            {
                var f = FramingGenerator.GenerateFramingGCode(
                    ws.Document, FramingMode.BoundingBox,
                    ws.Settings.Machine.DefaultFramingSpeed,
                    ws.Settings.Machine.DefaultFramingPowerS,
                    ws.Settings.Machine.MaxPwm,
                    1,
                    ws.Machine.Telemetry.WorkX,
                    ws.Machine.Telemetry.WorkY);
                await ws.Machine.StartFramingAsync(f);
                break;
            }
            case "framing-contour":
            {
                var f = FramingGenerator.GenerateFramingGCode(
                    ws.Document, FramingMode.RubberBand,
                    ws.Settings.Machine.DefaultFramingSpeed,
                    ws.Settings.Machine.DefaultFramingPowerS,
                    ws.Settings.Machine.MaxPwm,
                    1,
                    ws.Machine.Telemetry.WorkX,
                    ws.Machine.Telemetry.WorkY);
                await ws.Machine.StartFramingAsync(f);
                break;
            }
            case "start":
                await ws.Machine.StartStreamingAsync(
                    ws.Document.GetExecutableLines(),
                    StreamingMode.Buffered,
                    CancellationToken.None,
                    returnToOriginOnComplete: ws.Settings.Machine.ReturnToOriginOnJobComplete,
                    returnX: ws.Settings.Machine.ReturnOriginXMm,
                    returnY: ws.Settings.Machine.ReturnOriginYMm,
                    jobName: ws.Document.JobName,
                    estimatedDuration: ws.Document.EstimatedDuration,
                    exhaustPostJobSeconds: ws.Settings.Machine.ExhaustPostJobSeconds,
                    exhaustOnCmd: ws.Settings.Machine.ExhaustOnCommand,
                    exhaustOffCmd: ws.Settings.Machine.ExhaustOffCommand);
                break;
            case "pause": await ws.Machine.PauseJobAsync(); break;
            case "resume": await ws.Machine.ResumeJobAsync(); break;
            case "stop": await ws.Machine.EmergencyStopAsync(); break;
            default: throw new ArgumentException($"Ação desconhecida: {action}");
        }
    }
}
