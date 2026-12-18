using System.Globalization;
using System.Text.Json;
using LaserIA.AI.Gemini;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using LaserIA.Core.Materials;
using LaserIA.Machine.Controller;

namespace LaserIA.AI.Agent;

public sealed record ToolExecutionOutcome(
    string ResultJson,
    string HumanSummary,
    PendingSafetyAction? PendingAction = null,
    GeminiMediaAttachment? CapturedMedia = null);

public sealed class AiToolExecutor
{
    private readonly IWorkspaceContext _ws;
    private readonly MaterialLibraryService _materials;
    private readonly SafetyGate _safety;

    public AiToolExecutor(IWorkspaceContext ws, MaterialLibraryService materials, SafetyGate safety)
    {
        _ws = ws;
        _materials = materials;
        _safety = safety;
    }

    public async Task<ToolExecutionOutcome> ExecuteAsync(GeminiToolCall call, CancellationToken ct = default)
    {
        try
        {
            var args = call.Arguments;
            switch (call.Name)
            {
                case "get_workspace_state":
                    return ExecGetWorkspaceState();
                case "capture_camera_view":
                    return ExecCaptureCameraView();
                case "list_materials":
                    return ExecListMaterials(args);
                case "save_material_preset":
                    return ExecSaveMaterial(args);
                case "record_material_feedback":
                    return ExecRecordFeedback(args);
                case "enhance_active_image":
                    return ExecEnhanceImage(args);
                case "configure_image_engraving":
                    return ExecConfigureImageEngraving(args);
                case "configure_svg_layers":
                    return ExecConfigureSvgLayers(args);
                case "configure_cut_around":
                    return ExecConfigureCutAround(args);
                case "position_transform_job":
                    return ExecPositionTransform(args);
                case "create_quick_shape":
                    return ExecQuickShape(args);
                case "create_custom_craft":
                    return ExecCustomCraft(args);
                case "create_keychain_jig":
                    return ExecKeychainJig(args);
                case "create_material_test_grid":
                    return ExecMaterialTestGrid(args);
                case "configure_rotary_axis":
                    return ExecRotary(args);
                case "read_grbl_settings":
                    return await ExecReadGrblSettingsAsync(ct);
                case "export_gcode":
                    return ExecExportGCode(args);
                case "clear_workspace":
                    _ws.ClearWorkspace();
                    return new(OkJson(new { cleared = true }), "Mesa limpa");
                case "simulate_job_summary":
                    return ExecSimulateSummary();
                case "request_framing":
                {
                    var p = _safety.CreateFramingAction(_ws, GetStr(args, "mode"), GetIntN(args, "speed_mm_min"), GetIntN(args, "guide_power_s"), GetIntN(args, "loops"));
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_start_job":
                {
                    var p = _safety.CreateStartJobAction(_ws);
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_machine_action":
                {
                    var actStr = GetStr(args, "action") ?? "GoOrigin";
                    var act = Enum.TryParse<MachineQuickAction>(actStr, true, out var parsed) ? parsed : MachineQuickAction.GoOrigin;
                    var p = _safety.CreateMachineAction(_ws, act, GetLengthMm(args, "dx_mm", 0), GetLengthMm(args, "dy_mm", 0), GetLengthMm(args, "dz_mm", 0), GetInt(args, "feed_mm_min", 2000));
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_job_control":
                {
                    var cmdStr = GetStr(args, "command") ?? "Pause";
                    var kind = Enum.TryParse<JobControlKind>(cmdStr, true, out var parsed) ? parsed : JobControlKind.Pause;
                    var p = _safety.CreateJobControlAction(_ws, kind);
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                case "request_update_grbl_setting":
                {
                    int num = GetInt(args, "setting_number", 101);
                    double val = GetDouble(args, "value", 80);
                    var p = _safety.CreateUpdateSettingAction(_ws, num, val);
                    return new(OkJson(new { pendingConfirmation = true, actionId = p.Id, p.Title, p.Summary, p.Warnings }), $"Aguardando confirmação: {p.Title}", p);
                }
                default:
                    return new(ErrJson($"Ferramenta desconhecida: {call.Name}"), $"Erro: {call.Name}");
            }
        }
        catch (Exception ex)
        {
            return new(ErrJson(ex.Message), $"Falha em {call.Name}: {ex.Message}");
        }
    }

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
                zStepMm = s.LastRasterConfig.ZStepMm,
                airAssist = s.LastRasterConfig.AirAssist,
                qualityLinesPerMm = s.LastRasterConfig.QualityLinesPerMm,
                laserMode = s.LastRasterConfig.LaserMode,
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

    private ToolExecutionOutcome ExecEnhanceImage(Dictionary<string, JsonElement> args)
    {
        var snap = _ws.GetSnapshotInfo();
        var opts = (snap.LastRasterConfig?.PhotoOptions ?? new PhotoStudioOptions()).Clone();
        if (Has(args, "brightness")) opts.Brightness = GetInt(args, "brightness", opts.Brightness);
        if (Has(args, "contrast")) opts.Contrast = GetInt(args, "contrast", opts.Contrast);
        if (Has(args, "gamma")) opts.Gamma = GetDouble(args, "gamma", opts.Gamma);
        if (Has(args, "white_clip")) opts.WhiteClip = GetInt(args, "white_clip", opts.WhiteClip);
        if (Has(args, "sharpen")) opts.SharpenAmount = GetDouble(args, "sharpen", opts.SharpenAmount);
        if (Has(args, "invert")) opts.Invert = GetBool(args, "invert", opts.Invert);
        if (Has(args, "auto_enhance")) opts.AutoEnhance = GetBool(args, "auto_enhance", opts.AutoEnhance);
        if (Has(args, "circle_mask")) opts.CircleMask = GetBool(args, "circle_mask", opts.CircleMask);
        if (Has(args, "rotate_deg")) opts.RotateDegrees = GetInt(args, "rotate_deg", opts.RotateDegrees);

        _ws.ApplyPhotoOptionsAndRefresh(opts);
        return new(OkJson(opts), "Ajustes PhotoStudio aplicados à imagem");
    }

    private ToolExecutionOutcome ExecConfigureImageEngraving(Dictionary<string, JsonElement> args)
    {
        var snap = _ws.GetSnapshotInfo();
        var prev = snap.LastRasterConfig;
        var currentBounds = _ws.Document.EngravingBounds.IsValid ? _ws.Document.EngravingBounds : _ws.Document.DrawingBounds;

        var selectedTool = prev?.Tool ?? RasterToolMode.Line2Line;
        if (Enum.TryParse<RasterToolMode>(GetStr(args, "tool"), true, out var parsedTool))
            selectedTool = parsedTool;
        bool isVectorTool = selectedTool is RasterToolMode.Vectorize or RasterToolMode.Centerline;

        var reqWidthOpt = GetLengthMmN(args, "width_mm", "width_cm");
        var reqHeightOpt = GetLengthMmN(args, "height_mm", "height_cm");
        bool hasWidth = reqWidthOpt.HasValue && reqWidthOpt.Value > 0;
        bool hasHeight = reqHeightOpt.HasValue && reqHeightOpt.Value > 0;

        double targetWidthMm;
        double targetHeightMm;
        if (hasWidth && hasHeight)
        {
            targetWidthMm = reqWidthOpt!.Value;
            targetHeightMm = reqHeightOpt!.Value;
        }
        else if (hasHeight)
        {
            // Height-only: clear width so aspect ratio is preserved cleanly
            targetWidthMm = 0.0;
            targetHeightMm = reqHeightOpt!.Value;
        }
        else if (hasWidth)
        {
            targetWidthMm = reqWidthOpt!.Value;
            targetHeightMm = 0.0;
        }
        else if (currentBounds.IsValid)
        {
            // Preserve the user's current placed size on the bed
            targetWidthMm = currentBounds.Width;
            targetHeightMm = currentBounds.Height;
        }
        else
        {
            targetWidthMm = prev?.WidthMm ?? 80.0;
            targetHeightMm = prev?.HeightMm ?? 0.0;
        }

        double offsetX = GetLengthMmN(args, "offset_x_mm", "offset_x_cm")
                         ?? (currentBounds.IsValid ? currentBounds.MinX : (prev?.OffsetXMm ?? 0.0));
        double offsetY = GetLengthMmN(args, "offset_y_mm", "offset_y_cm")
                         ?? (currentBounds.IsValid ? currentBounds.MinY : (prev?.OffsetYMm ?? 0.0));

        // For Vectorize/Centerline cut-only workflows, default to 1 pass and do not preserve redundant CutAround
        int defaultPasses = isVectorTool ? 1 : (prev?.Passes ?? 1);
        int passes = Math.Clamp(GetInt(args, "passes", defaultPasses), 1, 20);
        bool defaultPreserveCut = !isVectorTool;
        bool preserveCut = Has(args, "preserve_cut_around")
            ? GetBool(args, "preserve_cut_around", defaultPreserveCut)
            : defaultPreserveCut;

        var req = new RasterJobRequest
        {
            Tool = selectedTool,
            Dithering = prev?.Dithering ?? DitheringAlgorithm.FloydSteinberg,
            SpeedMmMin = GetInt(args, "speed_mm_min", isVectorTool ? 150 : (prev?.SpeedMmMin ?? 3500)),
            MaxPowerPct = GetInt(args, "max_power_pct", isVectorTool ? 98 : (prev?.MaxPowerPct ?? 45)),
            MinPowerPct = GetInt(args, "min_power_pct", prev?.MinPowerPct ?? 0),
            LaserMode = GetStr(args, "laser_mode") ?? (isVectorTool ? "M3" : (prev?.LaserMode ?? "M4")),
            QualityLinesPerMm = GetDouble(args, "quality_lines_mm", prev?.QualityLinesPerMm ?? 8.0),
            WidthMm = targetWidthMm,
            HeightMm = targetHeightMm,
            OffsetXMm = offsetX,
            OffsetYMm = offsetY,
            Passes = passes,
            CrossHatch = isVectorTool ? false : GetBool(args, "cross_hatch", prev?.CrossHatch ?? false),
            ZStepMm = GetLengthMm(args, "z_step_mm", prev?.ZStepMm ?? 0.0),
            AirAssist = GetBool(args, "air_assist", isVectorTool || (prev?.AirAssist ?? false)),
            MaxPwm = _ws.Settings.Machine.MaxPwm,
            PhotoOptions = (prev?.PhotoOptions ?? new PhotoStudioOptions()).Clone()
        };

        if (Enum.TryParse<DitheringAlgorithm>(GetStr(args, "dithering"), true, out var dith))
            req.Dithering = dith;

        var res = _ws.BuildImageEngraving(req, preserveCut);
        var b = _ws.Document.DrawingBounds;
        return new(OkJson(new
            {
                widthMm = Math.Round(res.WidthMm, 2),
                heightMm = Math.Round(res.HeightMm, 2),
                widthCm = Math.Round(res.WidthMm / 10.0, 2),
                heightCm = Math.Round(res.HeightMm / 10.0, 2),
                drawingWidthMm = Math.Round(b.Width, 2),
                drawingHeightMm = Math.Round(b.Height, 2),
                minX = Math.Round(b.MinX, 2),
                minY = Math.Round(b.MinY, 2),
                lines = res.LineCount,
                tool = req.Tool.ToString(),
                laserMode = req.LaserMode,
                speedMmMin = req.SpeedMmMin,
                maxPowerPct = req.MaxPowerPct,
                minPowerPct = req.MinPowerPct,
                passes = req.Passes,
                crossHatch = req.CrossHatch,
                zStepMm = req.ZStepMm,
                airAssist = req.AirAssist,
                qualityLinesPerMm = req.QualityLinesPerMm,
                invert = req.PhotoOptions.Invert,
                cutAroundPreserved = _ws.Document.HasCutAround
            }),
            $"{(isVectorTool ? "Corte vetorial" : "Gravação")} configurado ({b.Width:0.#}x{b.Height:0.#} mm / {b.Width / 10.0:0.##}x{b.Height / 10.0:0.##} cm @ X{b.MinX:0.#} Y{b.MinY:0.#}, {req.Tool}, {req.SpeedMmMin} mm/min, {req.MaxPowerPct}%, {req.Passes}x{(req.CrossHatch ? " CrossHatch" : "")})");
    }

    private ToolExecutionOutcome ExecConfigureSvgLayers(Dictionary<string, JsonElement> args)
    {
        var snap = _ws.GetSnapshotInfo();
        if (!snap.HasActiveSvg || snap.Layers.Count == 0)
            return new(ErrJson("Não há arquivo SVG/DXF com camadas carregado no momento."), "Sem SVG ativo");

        var code = GetStr(args, "layer_code") ?? "ALL";
        var layers = snap.Layers.Select(l => l.Clone()).ToList();

        foreach (var layer in layers)
        {
            if (!string.Equals(code, "ALL", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(layer.Code, code, StringComparison.OrdinalIgnoreCase))
                continue;

            if (Enum.TryParse<LayerMode>(GetStr(args, "mode"), true, out var m)) layer.Mode = m;
            if (Has(args, "speed_mm_min")) layer.SpeedMmMin = GetInt(args, "speed_mm_min", layer.SpeedMmMin);
            if (Has(args, "max_power_pct")) layer.MaxPowerPct = GetInt(args, "max_power_pct", layer.MaxPowerPct);
            if (Has(args, "passes")) layer.Passes = GetInt(args, "passes", layer.Passes);
            if (Has(args, "z_step_mm")) layer.ZStepMm = GetDouble(args, "z_step_mm", layer.ZStepMm);
            if (Has(args, "air_assist")) layer.AirAssist = GetBool(args, "air_assist", layer.AirAssist);
            if (Has(args, "enabled")) layer.Enabled = GetBool(args, "enabled", layer.Enabled);
        }

        var res = _ws.ConfigureSvgLayers(layers);
        return new(OkJson(new { layers = res.Layers, widthMm = res.WidthMm, heightMm = res.HeightMm }),
            $"Camada(s) {code} atualizada(s)");
    }

    private ToolExecutionOutcome ExecConfigureCutAround(Dictionary<string, JsonElement> args)
    {
        bool enabled = GetBool(args, "enabled", true);
        if (!enabled)
        {
            _ws.DisableCutAround();
            return new(OkJson(new { enabled = false }), "Corte em volta desativado");
        }

        var cfg = _ws.Document.CutAroundConfig.Clone();
        cfg.Enabled = true;
        if (Enum.TryParse<CutAroundShape>(GetStr(args, "shape"), true, out var shape)) cfg.Shape = shape;
        cfg.MarginMm = GetLengthMm(args, "margin_mm", cfg.MarginMm, "margin_cm");
        cfg.CornerRadiusMm = GetLengthMm(args, "corner_radius_mm", cfg.CornerRadiusMm);
        cfg.SpeedMmMin = GetInt(args, "speed_mm_min", cfg.SpeedMmMin);
        cfg.PowerPercent = GetInt(args, "power_pct", cfg.PowerPercent);
        cfg.Passes = GetInt(args, "passes", cfg.Passes);
        cfg.LaserMode = GetStr(args, "laser_mode") ?? cfg.LaserMode;
        cfg.ZStepMm = GetLengthMm(args, "z_step_mm", cfg.ZStepMm);
        cfg.AirAssist = GetBool(args, "air_assist", cfg.AirAssist);
        cfg.SeparateParts = GetBool(args, "separate_parts", cfg.SeparateParts);
        cfg.PartMergeGapMm = GetLengthMm(args, "part_merge_gap_mm", cfg.PartMergeGapMm);
        cfg.IncludeInnerCuts = GetBool(args, "include_inner_cuts", cfg.IncludeInnerCuts);
        cfg.MinInnerCutAreaMm2 = GetDouble(args, "min_inner_cut_area_mm2", cfg.MinInnerCutAreaMm2);
        if (GetBool(args, "clear_manual_inner_cuts", false))
            cfg.ManualInnerCuts.Clear();

        if (args.TryGetValue("add_inner_cuts", out var cutsEl) && cutsEl.ValueKind == JsonValueKind.Array)
        {
            var bounds = _ws.Document.EngravingBounds.IsValid ? _ws.Document.EngravingBounds : _ws.Document.DrawingBounds;
            if (bounds.IsValid && bounds.Width > 0.2 && bounds.Height > 0.2)
            {
                foreach (var item in cutsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in item.EnumerateObject())
                        dict[p.Name] = p.Value;

                    var innerShape = Enum.TryParse<InnerCutShape>(GetStr(dict, "shape"), true, out var parsedInner)
                        ? parsedInner
                        : InnerCutShape.Rectangle;

                    double normX = 0.5, normY = 0.5, normW = 0.08, normH = 0.2;
                    if (Has(dict, "x_pct")) normX = GetDouble(dict, "x_pct", 50.0) / 100.0;
                    else if (Has(dict, "center_x_mm")) normX = (GetDouble(dict, "center_x_mm", bounds.CenterX) - bounds.MinX) / bounds.Width;

                    if (Has(dict, "y_pct")) normY = GetDouble(dict, "y_pct", 50.0) / 100.0;
                    else if (Has(dict, "center_y_mm")) normY = (GetDouble(dict, "center_y_mm", bounds.CenterY) - bounds.MinY) / bounds.Height;

                    double diamMm = GetDouble(dict, "diameter_mm", 0.0);
                    if (diamMm > 0)
                    {
                        normW = diamMm / bounds.Width;
                        normH = diamMm / bounds.Height;
                    }
                    else
                    {
                        if (Has(dict, "width_pct")) normW = GetDouble(dict, "width_pct", 8.0) / 100.0;
                        else if (Has(dict, "width_mm")) normW = GetDouble(dict, "width_mm", 4.0) / bounds.Width;

                        if (Has(dict, "height_pct")) normH = GetDouble(dict, "height_pct", 20.0) / 100.0;
                        else if (Has(dict, "height_mm")) normH = GetDouble(dict, "height_mm", 4.0) / bounds.Height;
                    }

                    cfg.ManualInnerCuts.Add(new ManualInnerCut
                    {
                        Id = Guid.NewGuid().ToString("N")[..8],
                        Shape = innerShape,
                        NormX = normX,
                        NormY = normY,
                        NormWidth = normW,
                        NormHeight = normH
                    });
                }
            }
        }

        _ws.ApplyCutAround(cfg);
        int polyCount = _ws.Document.CutAroundPolygons.Count;
        int innerCount = _ws.Document.CutAroundInnerCount;
        int outerCount = Math.Max(0, polyCount - innerCount);
        string partsDesc = innerCount > 0
            ? $"{innerCount} interno(s) + {outerCount} peça(s)"
            : $"{outerCount} peça(s)";
        return new(OkJson(new
            {
                enabled = true,
                shape = cfg.Shape.ToString(),
                polygonCount = polyCount,
                innerCutoutCount = innerCount,
                manualInnerCutCount = cfg.ManualInnerCuts.Count,
                outerPieceCount = outerCount,
                separateParts = cfg.SeparateParts,
                partMergeGapMm = cfg.PartMergeGapMm,
                includeInnerCuts = cfg.IncludeInnerCuts,
                minInnerCutAreaMm2 = cfg.MinInnerCutAreaMm2,
                marginMm = cfg.MarginMm,
                speedMmMin = cfg.SpeedMmMin,
                powerPercent = cfg.PowerPercent,
                passes = cfg.Passes,
                laserMode = cfg.LaserMode,
                zStepMm = cfg.ZStepMm,
                airAssist = cfg.AirAssist
            }),
            string.Format(CultureInfo.InvariantCulture,
                "Corte em volta ({0}, {1}, margem {2:0.#}mm, {3} mm/min, {4}%, {5}x) aplicado",
                cfg.Shape, partsDesc, cfg.MarginMm, cfg.SpeedMmMin, cfg.PowerPercent, cfg.Passes));
    }

    private ToolExecutionOutcome ExecPositionTransform(Dictionary<string, JsonElement> args)
    {
        _ws.PositionOrTransformJob(
            GetLengthMmN(args, "move_to_x_mm", "move_to_x_cm"),
            GetLengthMmN(args, "move_to_y_mm", "move_to_y_cm"),
            GetBool(args, "center_on_bed", false),
            GetBool(args, "reset_to_origin", false),
            GetLengthMmN(args, "translate_dx_mm"),
            GetLengthMmN(args, "translate_dy_mm"),
            GetDoubleN(args, "rotate_deg"),
            GetDoubleN(args, "scale_factor"),
            GetLengthMmN(args, "target_width_mm", "target_width_cm"),
            GetLengthMmN(args, "target_height_mm", "target_height_cm"),
            GetBool(args, "keep_aspect_ratio", true));

        var b = _ws.Document.DrawingBounds;
        return new(OkJson(new
            {
                minX = Math.Round(b.MinX, 2),
                minY = Math.Round(b.MinY, 2),
                widthMm = Math.Round(b.Width, 2),
                heightMm = Math.Round(b.Height, 2),
                widthCm = Math.Round(b.Width / 10.0, 2),
                heightCm = Math.Round(b.Height / 10.0, 2)
            }),
            $"Trabalho posicionado em X{b.MinX:0.#} Y{b.MinY:0.#} ({b.Width:0.#}x{b.Height:0.#} mm / {b.Width / 10.0:0.##}x{b.Height / 10.0:0.##} cm)");
    }

    private ToolExecutionOutcome ExecQuickShape(Dictionary<string, JsonElement> args)
    {
        var req = new QuickShapeRequest
        {
            Shape = Enum.TryParse<QuickShapeKind>(GetStr(args, "shape"), true, out var sk) ? sk : QuickShapeKind.Rectangle,
            WidthMm = GetLengthMm(args, "width_mm", 50, "width_cm"),
            HeightMm = GetLengthMm(args, "height_mm", 30, "height_cm"),
            DiameterMm = GetLengthMm(args, "diameter_mm", 40, "diameter_cm"),
            InnerHoleDiameterMm = GetLengthMm(args, "inner_hole_diameter_mm", 0),
            RadiusMm = GetLengthMm(args, "radius_mm", 25),
            Sides = GetInt(args, "sides", 6),
            Text = GetStr(args, "text") ?? "LASERIA",
            TextHeightMm = GetLengthMm(args, "text_height_mm", 10),
            GridCols = GetInt(args, "grid_cols", 1),
            GridRows = GetInt(args, "grid_rows", 1),
            SpeedMmMin = GetInt(args, "speed_mm_min", 600),
            PowerPct = GetInt(args, "power_pct", 85),
            Passes = GetInt(args, "passes", 1),
            LaserMode = GetStr(args, "laser_mode") ?? "M3",
            MaxPwm = _ws.Settings.Machine.MaxPwm
        };

        var gcode = QuickShapesGenerator.GenerateGCode(req);
        _ws.LoadGeneratedGCode(gcode, $"Forma {req.Shape}");
        return new(OkJson(new { shape = req.Shape.ToString(), lines = _ws.Document.LineCount }), $"Forma {req.Shape} criada na mesa");
    }

    private ToolExecutionOutcome ExecCustomCraft(Dictionary<string, JsonElement> args)
    {
        var req = new ParametricCraftRequest
        {
            Shape = Enum.TryParse<CraftOutlineShape>(GetStr(args, "shape"), true, out var sh) ? sh : CraftOutlineShape.Circle,
            WidthMm = GetLengthMm(args, "width_mm", 45, "width_cm"),
            HeightMm = GetLengthMm(args, "height_mm", 45, "height_cm"),
            Text = GetStr(args, "text") ?? "LASERIA",
            SubText = GetStr(args, "sub_text"),
            IncludeKeyringHole = GetBool(args, "include_hole", true),
            HoleDiameterMm = GetLengthMm(args, "hole_diameter_mm", 4.0),
            IncludeInnerBorder = GetBool(args, "include_inner_border", false),
            EngraveSpeedMmMin = GetInt(args, "engrave_speed", 3000),
            EngravePowerPct = GetInt(args, "engrave_power_pct", 40),
            CutSpeedMmMin = GetInt(args, "cut_speed", 200),
            CutPowerPct = GetInt(args, "cut_power_pct", 95),
            CutPasses = GetInt(args, "cut_passes", 1),
            GridCols = GetInt(args, "grid_cols", 1),
            GridRows = GetInt(args, "grid_rows", 1),
            MaxPwm = _ws.Settings.Machine.MaxPwm
        };

        var cmds = ParametricCraftGenerator.GenerateCommands(req);
        _ws.LoadGeneratedCommands(cmds, $"Peça {req.Shape}: {req.Text}");
        var b = _ws.Document.DrawingBounds;
        return new(OkJson(new { shape = req.Shape.ToString(), text = req.Text, widthMm = Math.Round(b.Width, 1), heightMm = Math.Round(b.Height, 1), lines = _ws.Document.LineCount }),
            $"Peça {req.Shape} \"{req.Text}\" ({req.WidthMm:0.#} mm) criada na mesa");
    }

    private ToolExecutionOutcome ExecKeychainJig(Dictionary<string, JsonElement> args)
    {
        var req = new KeychainJigRequest
        {
            Shape = Enum.TryParse<JigShape>(GetStr(args, "shape"), true, out var js) ? js : JigShape.Circle,
            DiameterMm = GetLengthMm(args, "diameter_mm", 40, "diameter_cm"),
            WidthMm = GetLengthMm(args, "width_mm", 40, "width_cm"),
            HeightMm = GetLengthMm(args, "height_mm", 30, "height_cm"),
            GridCols = GetInt(args, "cols", 2),
            GridRows = GetInt(args, "rows", 2),
            SpacingXMm = GetLengthMm(args, "spacing_mm", 5),
            SpacingYMm = GetLengthMm(args, "spacing_mm", 5),
            HoleDiameterMm = GetLengthMm(args, "hole_diameter_mm", 4.0),
            MaxPwm = _ws.Settings.Machine.MaxPwm
        };
        var gcode = KeychainJigGenerator.GenerateGCode(req);
        _ws.LoadGeneratedGCode(gcode, $"Gabarito Jig {req.GridCols}x{req.GridRows}");
        return new(OkJson(new { cols = req.GridCols, rows = req.GridRows }), $"Gabarito Jig {req.GridCols}x{req.GridRows} gerado");
    }

    private ToolExecutionOutcome ExecMaterialTestGrid(Dictionary<string, JsonElement> args)
    {
        var kind = GetStr(args, "test_kind") ?? "Grid";
        string gcode;
        if (string.Equals(kind, "CuttingTest", StringComparison.OrdinalIgnoreCase))
        {
            gcode = MaterialTestGenerator.GenerateCuttingTestGCode(
                GetInt(args, "min_speed", 100), GetInt(args, "max_speed", 600),
                GetInt(args, "columns", 5), GetInt(args, "max_power_pct", 95),
                GetInt(args, "passes", 1), _ws.Settings.Machine.MaxPwm);
        }
        else if (string.Equals(kind, "ShakeTest", StringComparison.OrdinalIgnoreCase))
        {
            gcode = MaterialTestGenerator.GenerateShakeTestGCode(40, GetInt(args, "max_speed", 3000), GetInt(args, "max_power_pct", 35), _ws.Settings.Machine.MaxPwm);
        }
        else
        {
            var req = new MaterialTestRequest
            {
                Title = GetStr(args, "title") ?? "TESTE MATERIAL",
                Mode = GetStr(args, "mode") ?? "Fill",
                Columns = GetInt(args, "columns", 5),
                Rows = GetInt(args, "rows", 5),
                MinSpeed = GetInt(args, "min_speed", 500),
                MaxSpeed = GetInt(args, "max_speed", 4000),
                MinPowerPct = GetInt(args, "min_power_pct", 10),
                MaxPowerPct = GetInt(args, "max_power_pct", 100),
                Passes = GetInt(args, "passes", 1),
                MaxPwm = _ws.Settings.Machine.MaxPwm
            };
            gcode = MaterialTestGenerator.GenerateTestGridGCode(req);
        }

        _ws.LoadGeneratedGCode(gcode, $"Teste de Material ({kind})");
        return new(OkJson(new { testKind = kind, lines = _ws.Document.LineCount }), $"Matriz de teste ({kind}) gerada na mesa");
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
        var obj = new
        {
            hasJob = s.HasJob,
            jobName = s.JobName,
            lines = s.LineCount,
            estimatedDuration = s.EstimatedDuration.ToString(@"hh\:mm\:ss"),
            laserDistanceMm = Math.Round(_ws.Document.TotalLaserDistanceMm, 1),
            travelDistanceMm = Math.Round(_ws.Document.TotalTravelDistanceMm, 1),
            bounds = s.DrawingBounds,
            cutAroundEnabled = s.CutAround.Enabled
        };
        return new(OkJson(obj), $"Simulação: {s.EstimatedDuration:mm\\:ss}, {_ws.Document.TotalLaserDistanceMm:0} mm de laser");
    }

    private static string OkJson(object data) => JsonSerializer.Serialize(new { ok = true, data });
    private static string ErrJson(string err) => JsonSerializer.Serialize(new { ok = false, error = err });

    private static bool Has(Dictionary<string, JsonElement> d, string k) => d.ContainsKey(k) && d[k].ValueKind != JsonValueKind.Null;
    private static string? GetStr(Dictionary<string, JsonElement> d, string k) =>
        d.TryGetValue(k, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    private static int GetInt(Dictionary<string, JsonElement> d, string k, int def)
    {
        if (!d.TryGetValue(k, out var el)) return def;
        if (el.ValueKind == JsonValueKind.Number)
            return el.TryGetInt32(out var v) ? v : (el.TryGetDouble(out var dv) ? (int)Math.Round(dv) : def);
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv)) return sv;
            if (double.TryParse(s?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sdv)) return (int)Math.Round(sdv);
        }
        return def;
    }
    private static int? GetIntN(Dictionary<string, JsonElement> d, string k)
    {
        if (!d.TryGetValue(k, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number) return (int)Math.Round(el.GetDouble());
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv)) return sv;
            if (double.TryParse(s?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sdv)) return (int)Math.Round(sdv);
        }
        return null;
    }
    private static double GetDouble(Dictionary<string, JsonElement> d, string k, double def)
    {
        if (!d.TryGetValue(k, out var el)) return def;
        if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString()?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
            return dv;
        return def;
    }
    private static double? GetDoubleN(Dictionary<string, JsonElement> d, string k)
    {
        if (!d.TryGetValue(k, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString()?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
            return dv;
        return null;
    }
    public static double? ParseLengthToMm(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            raw.Trim(),
            @"^\s*(?<val>[-+]?\d+(?:[.,]\d+)?)\s*(?<unit>mm|mil[ií]metros?|cm|cent[ií]metros?|m|metros?|pol|polegadas?|in|inch|inches|"")?\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        var numStr = m.Groups["val"].Value.Replace(',', '.');
        if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            return null;

        var unit = m.Groups["unit"].Value.ToLowerInvariant();
        double mult = unit switch
        {
            "cm" or "centimetro" or "centimetros" or "centímetro" or "centímetros" => 10.0,
            "m" or "metro" or "metros" => 1000.0,
            "in" or "inch" or "inches" or "pol" or "polegada" or "polegadas" or "\"" => 25.4,
            _ => 1.0
        };
        return val * mult;
    }

    private static double GetLengthMm(Dictionary<string, JsonElement> d, string mmKey, double def, string? cmKey = null) =>
        GetLengthMmN(d, mmKey, cmKey) ?? def;

    private static double? GetLengthMmN(Dictionary<string, JsonElement> d, string mmKey, string? cmKey = null)
    {
        if (d.TryGetValue(mmKey, out var el) && el.ValueKind != JsonValueKind.Null)
        {
            if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
            if (el.ValueKind == JsonValueKind.String)
            {
                var parsed = ParseLengthToMm(el.GetString());
                if (parsed.HasValue) return parsed.Value;
            }
        }

        if (!string.IsNullOrEmpty(cmKey) && d.TryGetValue(cmKey, out var cel) && cel.ValueKind != JsonValueKind.Null)
        {
            if (cel.ValueKind == JsonValueKind.Number) return cel.GetDouble() * 10.0;
            if (cel.ValueKind == JsonValueKind.String)
            {
                var s = cel.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s))
                {
                    bool hasUnit = System.Text.RegularExpressions.Regex.IsMatch(s, @"[a-zA-Z""]");
                    if (hasUnit)
                    {
                        var parsed = ParseLengthToMm(s);
                        if (parsed.HasValue) return parsed.Value;
                    }
                    else if (double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var cv))
                    {
                        return cv * 10.0;
                    }
                }
            }
        }

        return null;
    }

    private static bool GetBool(Dictionary<string, JsonElement> d, string k, bool def)
    {
        if (!d.TryGetValue(k, out var el)) return def;
        if (el.ValueKind is JsonValueKind.True or JsonValueKind.False) return el.GetBoolean();
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim().ToLowerInvariant();
            if (s is "true" or "1" or "sim" or "yes") return true;
            if (s is "false" or "0" or "nao" or "não" or "no") return false;
        }
        return def;
    }
}
