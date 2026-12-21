using System.Globalization;
using System.Text.Json;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using LaserIA.Core.Materials;

namespace LaserIA.AI.Agent;

public sealed partial class AiToolExecutor
{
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

        var reliefMode = prev?.ReliefMode ?? ReliefMode.None;
        if (Enum.TryParse<ReliefMode>(GetStr(args, "relief_mode"), true, out var parsedRelief))
            reliefMode = parsedRelief;
        var reliefDepth = GetStr(args, "relief_depth")?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(reliefDepth) && reliefMode == ReliefMode.None)
            reliefMode = ReliefMode.DeepUniform;

        double wattsScale = Math.Clamp(10.0 / Math.Max(2.0, _ws.Settings.Machine.OpticalPowerWatts), 0.4, 2.0);
        int defaultSpeed = isVectorTool ? 150 : (prev?.SpeedMmMin ?? 3500);
        int defaultPower = isVectorTool ? 98 : (prev?.MaxPowerPct ?? 45);
        int defaultPasses = isVectorTool ? 1 : (prev?.Passes ?? 1);
        bool defaultCrossHatch = prev?.CrossHatch ?? false;
        bool defaultCleanup = prev?.CleanupPass ?? false;
        bool defaultAir = isVectorTool || (prev?.AirAssist ?? false);

        if (!isVectorTool && reliefMode != ReliefMode.None)
        {
            defaultCrossHatch = true;
            defaultCleanup = true;
            defaultAir = true;
            (defaultSpeed, defaultPower, defaultPasses) = reliefDepth switch
            {
                "leve" => ((int)Math.Round(1800 / wattsScale), 70, 2),
                "profundo" => ((int)Math.Round(1100 / wattsScale), 92, 4),
                _ => ((int)Math.Round(1400 / wattsScale), 85, 3)
            };
            defaultSpeed = Math.Clamp(defaultSpeed, 400, 6000);
        }

        int passes = Math.Clamp(GetInt(args, "passes", defaultPasses), 1, 20);
        bool defaultPreserveCut = !isVectorTool;
        bool preserveCut = Has(args, "preserve_cut_around")
            ? GetBool(args, "preserve_cut_around", defaultPreserveCut)
            : defaultPreserveCut;

        var req = new RasterJobRequest
        {
            Tool = selectedTool,
            Dithering = prev?.Dithering ?? DitheringAlgorithm.FloydSteinberg,
            SpeedMmMin = GetInt(args, "speed_mm_min", defaultSpeed),
            MaxPowerPct = GetInt(args, "max_power_pct", defaultPower),
            MinPowerPct = GetInt(args, "min_power_pct", prev?.MinPowerPct ?? 0),
            LaserMode = GetStr(args, "laser_mode") ?? (isVectorTool ? "M3" : (prev?.LaserMode ?? "M4")),
            QualityLinesPerMm = GetDouble(args, "quality_lines_mm", prev?.QualityLinesPerMm ?? 8.0),
            WidthMm = targetWidthMm,
            HeightMm = targetHeightMm,
            OffsetXMm = offsetX,
            OffsetYMm = offsetY,
            Passes = passes,
            CrossHatch = isVectorTool ? false : GetBool(args, "cross_hatch", defaultCrossHatch),
            ReliefMode = isVectorTool ? ReliefMode.None : reliefMode,
            CleanupPass = isVectorTool ? false : GetBool(args, "cleanup_pass", defaultCleanup),
            OverscanMm = isVectorTool ? 0.0 : GetLengthMm(args, "overscan_mm", prev?.OverscanMm ?? 0.0),
            ZStepMm = GetLengthMm(args, "z_step_mm", prev?.ZStepMm ?? 0.0),
            AirAssist = GetBool(args, "air_assist", defaultAir),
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
                reliefMode = req.ReliefMode.ToString(),
                cleanupPass = req.CleanupPass,
                overscanMm = req.OverscanMm,
                zStepMm = req.ZStepMm,
                airAssist = req.AirAssist,
                qualityLinesPerMm = req.QualityLinesPerMm,
                invert = req.PhotoOptions.Invert,
                cutAroundPreserved = _ws.Document.HasCutAround
            }),
            $"{(isVectorTool ? "Corte vetorial" : "Gravação")} configurado ({b.Width:0.#}x{b.Height:0.#} mm / {b.Width / 10.0:0.##}x{b.Height / 10.0:0.##} cm @ X{b.MinX:0.#} Y{b.MinY:0.#}, {req.Tool}, {req.SpeedMmMin} mm/min, {req.MaxPowerPct}%, {req.Passes}x{(req.CrossHatch ? " CrossHatch" : "")}{(req.ReliefMode != ReliefMode.None ? $" {req.ReliefMode}" : "")}{(req.CleanupPass ? " +Limpeza" : "")})");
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
            if (Has(args, "kerf_mm")) layer.KerfMm = GetLengthMm(args, "kerf_mm", layer.KerfMm);
            if (Has(args, "tab_count")) layer.TabCount = GetInt(args, "tab_count", layer.TabCount);
            if (Has(args, "tab_width_mm")) layer.TabWidthMm = GetLengthMm(args, "tab_width_mm", layer.TabWidthMm);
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
        cfg.KerfMm = GetLengthMm(args, "kerf_mm", cfg.KerfMm);
        cfg.TabCount = GetInt(args, "tab_count", cfg.TabCount);
        cfg.TabWidthMm = GetLengthMm(args, "tab_width_mm", cfg.TabWidthMm);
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
                kerfMm = cfg.KerfMm,
                tabCount = cfg.TabCount,
                tabWidthMm = cfg.TabWidthMm,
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
            FontFamily = GetStr(args, "font_family") ?? TrueTypeFontEngine.HersheyLabel,
            FontFill = GetBool(args, "font_fill", false),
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
            FontFamily = GetStr(args, "font_family") ?? TrueTypeFontEngine.HersheyLabel,
            FontFill = GetBool(args, "font_fill", false),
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
        return new(OkJson(new { shape = req.Shape.ToString(), text = req.Text, font = req.FontFamily, widthMm = Math.Round(b.Width, 1), heightMm = Math.Round(b.Height, 1), lines = _ws.Document.LineCount }),
            $"Peça {req.Shape} \"{req.Text}\" ({req.WidthMm:0.#} mm) criada na mesa");
    }

    private ToolExecutionOutcome ExecKeychainJig(Dictionary<string, JsonElement> args)
    {
        int cols = GetInt(args, "cols", 3);
        int rows = GetInt(args, "rows", 2);
        var shape = Enum.TryParse<JigShape>(GetStr(args, "shape"), true, out var js) ? js : JigShape.Circle;
        double diam = GetLengthMm(args, "diameter_mm", 45, "diameter_cm");
        double w = GetLengthMm(args, "width_mm", diam, "width_cm");
        double h = GetLengthMm(args, "height_mm", shape == JigShape.Rectangle ? 30 : w, "height_cm");
        double spacing = GetLengthMm(args, "spacing_mm", 6);
        var name = GetStr(args, "name") ?? $"Gabarito {shape} {cols}x{rows}";

        var preset = new JigPreset
        {
            Name = name,
            Shape = shape,
            DiameterMm = diam,
            WidthMm = w,
            HeightMm = h,
            CornerRadiusMm = GetLengthMm(args, "corner_radius_mm", 4.0),
            ClearanceMm = GetLengthMm(args, "clearance_mm", 0.3),
            GridCols = cols,
            GridRows = rows,
            SpacingXMm = spacing,
            SpacingYMm = spacing,
            OriginXMm = GetLengthMm(args, "origin_x_mm", 10.0, "origin_x_cm"),
            OriginYMm = GetLengthMm(args, "origin_y_mm", 10.0, "origin_y_cm"),
            HoleDiameterMm = GetLengthMm(args, "hole_diameter_mm", 4.0),
            CutJigPockets = GetBool(args, "cut_pockets", true),
            CutSpeedMmMin = GetInt(args, "cut_speed", 200),
            CutPowerPct = GetInt(args, "cut_power_pct", 95),
            CutPasses = GetInt(args, "cut_passes", 1),
            ShowSlotNumbers = GetBool(args, "show_slot_numbers", true),
            IncludeAlignmentFrame = GetBool(args, "include_frame", true),
            AirAssist = _ws.Settings.Machine.HasAirAssist
        };
        preset.ValidateAndClamp();

        bool savePreset = GetBool(args, "save_preset", true);
        if (savePreset)
            preset = _jigs.Upsert(preset);

        _ws.SetActiveJig(preset);
        var cmds = KeychainJigGenerator.GenerateJigCutCommands(preset, _ws.Settings.Machine.MaxPwm);
        _ws.LoadGeneratedCommands(cmds, $"Gabarito: {preset.Name}");
        var slots = KeychainJigGenerator.ComputeSlots(preset);

        return new(OkJson(new
            {
                jigId = preset.Id,
                name = preset.Name,
                cols = preset.GridCols,
                rows = preset.GridRows,
                slotCount = slots.Count,
                clearanceMm = preset.ClearanceMm,
                cutPockets = preset.CutJigPockets,
                saved = savePreset,
                nextStep = "Após cortar o gabarito e encaixar os chaveiros nos slots, use engrave_keychain_jig_batch para gravar o lote."
            }),
            $"Gabarito '{preset.Name}' ({preset.GridCols}x{preset.GridRows}, {slots.Count} slots, folga {preset.ClearanceMm:0.##}mm) gerado e salvo");
    }

    private ToolExecutionOutcome ExecListKeychainJigs()
    {
        var all = _jigs.GetAll();
        var active = _ws.ActiveJig;
        return new(OkJson(new
            {
                activeJig = active == null ? null : new { active.Id, active.Name, active.GridCols, active.GridRows, slotCount = active.GridCols * active.GridRows },
                savedCount = all.Count,
                jigs = all.Select(j => new { j.Id, j.Name, shape = j.Shape.ToString(), j.DiameterMm, j.WidthMm, j.HeightMm, j.GridCols, j.GridRows, j.ClearanceMm, slotCount = j.GridCols * j.GridRows })
            }),
            $"Gabaritos salvos: {all.Count}");
    }

    private ToolExecutionOutcome ExecEngraveKeychainJigBatch(Dictionary<string, JsonElement> args)
    {
        var lookup = GetStr(args, "jig_name_or_id");
        JigPreset? jig = !string.IsNullOrWhiteSpace(lookup)
            ? _jigs.GetByIdOrName(lookup)
            : _ws.ActiveJig ?? _jigs.GetAll().FirstOrDefault();

        if (jig == null)
            return new(ErrJson("Nenhum gabarito salvo ou ativo encontrado. Crie primeiro um gabarito com create_keychain_jig."), "Sem gabarito ativo");

        _ws.SetActiveJig(jig);
        var modeStr = GetStr(args, "source_mode") ?? "ActiveImage";
        var sourceMode = Enum.TryParse<JigBatchSourceMode>(modeStr, true, out var parsedMode)
            ? parsedMode
            : JigBatchSourceMode.ActiveImage;

        var texts = GetStringList(args, "texts");
        var subTexts = GetStringList(args, "sub_texts");
        var enabledSlots = GetIntList(args, "enabled_slots");
        var reliefMode = Enum.TryParse<ReliefMode>(GetStr(args, "relief_mode"), true, out var rm) ? rm : ReliefMode.None;

        var req = new JigBatchEngraveRequest
        {
            Jig = jig,
            SourceMode = sourceMode,
            SlotTexts = texts,
            SlotSubTexts = subTexts,
            EnabledSlots = enabledSlots.Count > 0 ? enabledSlots : null,
            CsvText = GetStr(args, "csv_text"),
            OptimizeSlotOrder = GetBool(args, "optimize_slot_order", true),
            FontFamily = GetStr(args, "font_family") ?? TrueTypeFontEngine.HersheyLabel,
            FontFill = GetBool(args, "font_fill", false),
            PaddingMm = GetLengthMm(args, "padding_mm", 3.0),
            SpeedMmMin = GetInt(args, "speed_mm_min", reliefMode != ReliefMode.None ? 1400 : 3000),
            MaxPowerPct = GetInt(args, "max_power_pct", reliefMode != ReliefMode.None ? 85 : 45),
            Passes = GetInt(args, "passes", reliefMode != ReliefMode.None ? 3 : 1),
            ReliefMode = reliefMode,
            CrossHatch = GetBool(args, "cross_hatch", reliefMode != ReliefMode.None),
            CleanupPass = GetBool(args, "cleanup_pass", reliefMode != ReliefMode.None),
            AirAssist = GetBool(args, "air_assist", reliefMode != ReliefMode.None),
            ZStepMm = GetLengthMm(args, "z_step_mm", 0.0),
            PhotoOptions = _ws.GetSnapshotInfo().LastRasterConfig?.PhotoOptions?.Clone()
        };

        var cmds = KeychainJigGenerator.GenerateBatchEngraveCommands(jig, req, _ws.GetActiveImageBytes(), _ws.Settings.Machine.MaxPwm);
        _ws.LoadGeneratedCommands(cmds, $"Lote ({sourceMode}): {jig.Name}");
        int count = req.EnabledSlots?.Count ?? (jig.GridCols * jig.GridRows);
        return new(OkJson(new
            {
                jigName = jig.Name,
                sourceMode = sourceMode.ToString(),
                targetSlots = count,
                lineCount = _ws.Document.LineCount,
                reliefMode = req.ReliefMode.ToString(),
                passes = req.Passes
            }),
            $"Lote de gravação no gabarito '{jig.Name}' ({count} slots, {sourceMode}) gerado na mesa");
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
        else if (string.Equals(kind, "RampTest", StringComparison.OrdinalIgnoreCase))
        {
            gcode = MaterialTestGenerator.GenerateRampTestGCode(120, 5, 3.0, GetInt(args, "max_speed", 1500), GetInt(args, "max_power_pct", 35), _ws.Settings.Machine.MaxPwm);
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
}
