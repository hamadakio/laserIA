using System.Text.Json;
using LaserIA.AI.Gemini;
using LaserIA.Core.GCode;
using LaserIA.Core.Materials;
using LaserIA.Machine.Controller;

namespace LaserIA.AI.Agent;

public sealed partial class AiToolExecutor
{
    private ToolExecutionOutcome ExecGetWorkspaceState()
    {
        var s = _ws.GetSnapshotInfo();
        var t = _ws.Machine.Telemetry;
        var mp = _ws.Settings.Machine;
        var obj = new
        {
            machine = new
            {
                connected = t.IsConnected,
                transport = _ws.Machine.ActiveTransportName,
                state = t.RawState,
                workX = Math.Round(t.WorkX, 2),
                workY = Math.Round(t.WorkY, 2),
                workZ = Math.Round(t.WorkZ, 2),
                bedWidthMm = mp.BedWidthMm,
                bedHeightMm = mp.BedHeightMm,
                maxPwm = mp.MaxPwm,
                laserType = mp.LaserType.ToString(),
                opticalWatts = mp.OpticalPowerWatts,
                hasAirAssist = mp.HasAirAssist
            },
            activeImage = s.HasActiveImage ? new { name = s.ActiveImageName, widthPx = s.ImageWidthPx, heightPx = s.ImageHeightPx } : null,
            activeSvg = s.HasActiveSvg ? new { name = s.ActiveSvgName, layers = s.Layers } : null,
            job = new
            {
                hasJob = s.HasJob,
                name = s.JobName,
                lineCount = s.LineCount,
                boundsValid = s.DrawingBounds.IsValid,
                minX = Math.Round(s.DrawingBounds.MinX, 2),
                maxX = Math.Round(s.DrawingBounds.MaxX, 2),
                minY = Math.Round(s.DrawingBounds.MinY, 2),
                maxY = Math.Round(s.DrawingBounds.MaxY, 2),
                widthMm = Math.Round(s.DrawingBounds.Width, 2),
                heightMm = Math.Round(s.DrawingBounds.Height, 2),
                widthCm = Math.Round(s.DrawingBounds.Width / 10.0, 2),
                heightCm = Math.Round(s.DrawingBounds.Height / 10.0, 2),
                estimatedMinutes = Math.Round(s.EstimatedDuration.TotalMinutes, 2),
                cutAround = s.CutAround,
                cutAroundPolygonCount = _ws.Document.CutAroundPolygons.Count
            },
            rasterConfig = s.LastRasterConfig == null ? null : new
            {
                tool = s.LastRasterConfig.Tool.ToString(),
                speedMmMin = s.LastRasterConfig.SpeedMmMin,
                maxPowerPct = s.LastRasterConfig.MaxPowerPct,
                minPowerPct = s.LastRasterConfig.MinPowerPct,
                passes = s.LastRasterConfig.Passes,
                crossHatch = s.LastRasterConfig.CrossHatch,
                reliefMode = s.LastRasterConfig.ReliefMode.ToString(),
                cleanupPass = s.LastRasterConfig.CleanupPass,
                overscanMm = s.LastRasterConfig.OverscanMm,
                zStepMm = s.LastRasterConfig.ZStepMm,
                airAssist = s.LastRasterConfig.AirAssist,
                qualityLinesPerMm = s.LastRasterConfig.QualityLinesPerMm,
                invert = s.LastRasterConfig.PhotoOptions.Invert,
                widthMm = s.LastRasterConfig.WidthMm,
                heightMm = s.LastRasterConfig.HeightMm
            },
            camera = new { hasFrame = s.CameraHasFrame, isCalibrated = s.CameraIsCalibrated }
        };
        return new(OkJson(obj), "Estado da mesa consultado");
    }

    private ToolExecutionOutcome ExecCaptureCameraView()
    {
        var jpg = _ws.GetLatestCameraBedJpeg();
        if (jpg == null || jpg.Length == 0)
            return new(ErrJson("Nenhuma imagem recebida da câmera Wi-Fi ainda. Peça ao usuário para abrir o QR Code no celular."), "Câmera sem frame");

        var s = _ws.GetSnapshotInfo();
        var media = new GeminiMediaAttachment("image/jpeg", Convert.ToBase64String(jpg));
        var payload = OkJson(new
        {
            captured = true,
            calibrated = s.CameraIsCalibrated,
            bedWidthMm = _ws.Settings.Machine.BedWidthMm,
            bedHeightMm = _ws.Settings.Machine.BedHeightMm,
            note = s.CameraIsCalibrated
                ? "Imagem retificada exatamente para 0..BedWidthMm x 0..BedHeightMm (canto inferior esquerdo = X0 Y0)."
                : "Imagem bruta da câmera (não calibrada em 4 pontos ainda)."
        });
        return new(payload, "Foto da câmera da mesa capturada para visão", CapturedMedia: media);
    }

    private ToolExecutionOutcome ExecListMaterials(Dictionary<string, JsonElement> args)
    {
        var query = GetStr(args, "query");
        var list = _materials.Search(query);
        var hist = _materials.GetRecentHistory(8);
        return new(OkJson(new { count = list.Count, materials = list.Take(15), recentFeedbacks = hist }), $"Materiais encontrados: {list.Count}");
    }

    private ToolExecutionOutcome ExecSaveMaterial(Dictionary<string, JsonElement> args)
    {
        var name = GetStr(args, "name") ?? throw new InvalidOperationException("Nome do material é obrigatório.");
        var existing = _materials.Search(name).FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) ?? new MaterialPreset { Name = name };
        existing.Category = GetStr(args, "category") ?? existing.Category;
        existing.ThicknessMm = GetDouble(args, "thickness_mm", existing.ThicknessMm);
        existing.EngraveSpeedMmMin = GetInt(args, "engrave_speed", existing.EngraveSpeedMmMin);
        existing.EngraveMaxPowerPct = GetInt(args, "engrave_max_power_pct", existing.EngraveMaxPowerPct);
        existing.EngraveMinPowerPct = GetInt(args, "engrave_min_power_pct", existing.EngraveMinPowerPct);
        existing.EngraveLaserMode = GetStr(args, "engrave_mode") ?? existing.EngraveLaserMode;
        existing.CutSpeedMmMin = GetInt(args, "cut_speed", existing.CutSpeedMmMin);
        existing.CutPowerPct = GetInt(args, "cut_power_pct", existing.CutPowerPct);
        existing.CutPasses = GetInt(args, "cut_passes", existing.CutPasses);
        existing.CutAirAssist = GetBool(args, "cut_air_assist", existing.CutAirAssist);
        existing.Notes = GetStr(args, "notes") ?? existing.Notes;

        var saved = _materials.Upsert(existing);
        return new(OkJson(saved), $"Preset salvo: {saved.Name}");
    }

    private ToolExecutionOutcome ExecRecordFeedback(Dictionary<string, JsonElement> args)
    {
        var mat = GetStr(args, "material_name") ?? "Material";
        var op = GetStr(args, "operation") ?? "Engrave";
        var outcomeStr = GetStr(args, "outcome") ?? "Perfect";
        var outcome = Enum.TryParse<FeedbackOutcome>(outcomeStr, true, out var o) ? o : FeedbackOutcome.Perfect;
        int speed = GetInt(args, "used_speed", 0);
        int power = GetInt(args, "used_power_pct", 0);
        int passes = GetInt(args, "used_passes", 1);
        var note = GetStr(args, "note") ?? string.Empty;
        bool autoAdjust = GetBool(args, "auto_adjust", true);

        var (entry, updated) = _materials.RecordFeedback(mat, op, outcome, speed, power, passes, note, autoAdjust);
        return new(OkJson(new { feedback = entry, updatedPreset = updated }), $"Aprendizado registrado: {entry.MaterialName} ({entry.Outcome})");
    }

    private ToolExecutionOutcome ExecRotary(Dictionary<string, JsonElement> args)
    {
        var mech = Enum.TryParse<RotaryMechanism>(GetStr(args, "mechanism"), true, out var rm) ? rm : RotaryMechanism.Roller;
        var settings = _ws.Machine.GetGrblSettingsSnapshot();
        double orig101 = settings.TryGetValue(101, out var v) ? v : 80.0;
        var res = RotaryCalculator.Calculate(
            mech,
            GetLengthMm(args, "object_diameter_mm", 75, "object_diameter_cm"),
            GetLengthMm(args, "roller_diameter_mm", 20, "roller_diameter_cm"),
            GetDouble(args, "motor_steps_per_rev", 3200),
            GetDouble(args, "gear_ratio", 1.0),
            orig101);
        return new(OkJson(res), $"Rotary calculado: $101 recomendado = {res.RecommendedYStepsPerMm}");
    }

    private async Task<ToolExecutionOutcome> ExecReadGrblSettingsAsync(CancellationToken ct)
    {
        if (!_ws.Machine.IsConnected)
            return new(ErrJson("Máquina não conectada."), "Máquina desconectada");
        var dict = await _ws.Machine.ReadGrblSettingsAsync(ct);
        return new(OkJson(dict), $"Parâmetros GRBL lidos ({dict.Count} itens)");
    }

    private ToolExecutionOutcome ExecExportGCode(Dictionary<string, JsonElement> args)
    {
        if (_ws.Document.IsEmpty)
            return new(ErrJson("Nenhum G-code na mesa para exportar."), "Mesa vazia");
        var path = _ws.ExportGCodeToFile(GetStr(args, "file_name"));
        return new(OkJson(new { exportedPath = path }), $"G-code exportado em {Path.GetFileName(path)}");
    }

    private ToolExecutionOutcome ExecSimulateSummary()
    {
        var s = _ws.GetSnapshotInfo();
        var cost = JobCostCalculator.Calculate(_ws.Document, _ws.Settings.Machine);
        var obj = new
        {
            hasJob = s.HasJob,
            jobName = s.JobName,
            lines = s.LineCount,
            estimatedDuration = s.EstimatedDuration.ToString(@"hh\:mm\:ss"),
            laserDistanceMm = Math.Round(_ws.Document.TotalLaserDistanceMm, 1),
            travelDistanceMm = Math.Round(_ws.Document.TotalTravelDistanceMm, 1),
            bounds = s.DrawingBounds,
            cutAroundEnabled = s.CutAround.Enabled,
            costEstimate = cost
        };
        return new(OkJson(obj), $"Simulação: {s.EstimatedDuration:mm\\:ss}, {_ws.Document.TotalLaserDistanceMm:0} mm de laser, custo est. {cost.CurrencySymbol} {cost.TotalCost:0.00}");
    }

    private ToolExecutionOutcome ExecGetJobHistory(Dictionary<string, JsonElement> args)
    {
        int limit = Math.Clamp(GetInt(args, "limit", 20), 1, 100);
        var items = _history.GetAll(limit);
        var stats = _history.GetStats();
        return new(OkJson(new { stats, items }), $"Histórico: {stats.TotalJobs} trabalhos ({stats.CompletedJobs} concluídos)");
    }

    private ToolExecutionOutcome ExecConfigureAppSettings(Dictionary<string, JsonElement> args)
    {
        var mp = _ws.Settings.Machine;
        var notif = _ws.Settings.Notifications;

        if (Has(args, "return_to_origin_on_complete"))
            mp.ReturnToOriginOnJobComplete = GetBool(args, "return_to_origin_on_complete", mp.ReturnToOriginOnJobComplete);
        if (Has(args, "return_origin_x_mm"))
            mp.ReturnOriginXMm = GetLengthMm(args, "return_origin_x_mm", mp.ReturnOriginXMm);
        if (Has(args, "return_origin_y_mm"))
            mp.ReturnOriginYMm = GetLengthMm(args, "return_origin_y_mm", mp.ReturnOriginYMm);
        if (Has(args, "default_framing_speed"))
            mp.DefaultFramingSpeed = GetInt(args, "default_framing_speed", mp.DefaultFramingSpeed);
        if (Has(args, "default_framing_power_s"))
            mp.DefaultFramingPowerS = GetInt(args, "default_framing_power_s", mp.DefaultFramingPowerS);
        if (Has(args, "has_air_assist"))
            mp.HasAirAssist = GetBool(args, "has_air_assist", mp.HasAirAssist);
        if (Has(args, "notify_on_complete"))
            notif.NotifyOnComplete = GetBool(args, "notify_on_complete", notif.NotifyOnComplete);
        if (Has(args, "electricity_cost_per_kwh"))
            mp.ElectricityCostPerKwh = GetDouble(args, "electricity_cost_per_kwh", mp.ElectricityCostPerKwh);
        if (Has(args, "material_cost_per_m2"))
            mp.MaterialCostPerM2 = GetDouble(args, "material_cost_per_m2", mp.MaterialCostPerM2);
        if (Has(args, "machine_power_draw_watts"))
            mp.MachinePowerDrawWatts = GetDouble(args, "machine_power_draw_watts", mp.MachinePowerDrawWatts);
        if (Has(args, "machine_hourly_rate"))
            mp.MachineHourlyRate = GetDouble(args, "machine_hourly_rate", mp.MachineHourlyRate);

        _ws.SaveSettings();
        return new(OkJson(new
            {
                returnToOriginOnJobComplete = mp.ReturnToOriginOnJobComplete,
                returnOriginXMm = mp.ReturnOriginXMm,
                returnOriginYMm = mp.ReturnOriginYMm,
                defaultFramingSpeed = mp.DefaultFramingSpeed,
                defaultFramingPowerS = mp.DefaultFramingPowerS,
                hasAirAssist = mp.HasAirAssist,
                notifyOnComplete = notif.NotifyOnComplete,
                electricityCostPerKwh = mp.ElectricityCostPerKwh,
                materialCostPerM2 = mp.MaterialCostPerM2,
                machinePowerDrawWatts = mp.MachinePowerDrawWatts,
                machineHourlyRate = mp.MachineHourlyRate
            }),
            $"Configurações atualizadas (Retorno 0,0: {(mp.ReturnToOriginOnJobComplete ? $"Sim -> X{mp.ReturnOriginXMm:0.#} Y{mp.ReturnOriginYMm:0.#}" : "Não")})");
    }
}
