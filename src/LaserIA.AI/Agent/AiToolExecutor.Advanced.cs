using System.Text.Json;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using LaserIA.Machine.Controller;

namespace LaserIA.AI.Agent;

public sealed partial class AiToolExecutor
{
    private readonly LaserHourMeterService? _hourMeter;

    private ToolExecutionOutcome ExecApplyRotaryTransform(Dictionary<string, JsonElement> args)
    {
        if (_ws.Document.IsEmpty)
            return new(ErrJson("Nenhum trabalho carregado na mesa."), "Mesa vazia");

        double d1 = GetDouble(args, "diameter_large_mm", _ws.Settings.Rotary.DiameterLargeMm);
        double d2 = GetDouble(args, "diameter_small_mm", d1);
        double len = GetDouble(args, "cone_length_mm", _ws.Settings.Rotary.ConeLengthMm);
        double splitMm = GetDouble(args, "split_strip_mm", 0.0);
        double overlap = GetDouble(args, "overlap_mm", 0.15);
        bool useA = GetBool(args, "translate_to_axis_a", false);
        bool inDeg = GetBool(args, "axis_a_in_degrees", true);

        string gcode = _ws.Document.ExportGCodeText();
        if (Math.Abs(d1 - d2) >= 0.05)
            gcode = RotaryGeometryEngine.ApplyConeWarpToGCode(_ws.Document, d1, d2, len);
        if (splitMm >= 0.5)
        {
            var tmp = new GCodeDocument();
            tmp.LoadBaseCommands(GCodeParser.ParseLines(gcode.Split('\n')), "SplitTemp", _ws.Settings.Machine.MaxPwm);
            gcode = RotaryGeometryEngine.ApplySplitMarking(tmp, splitMm);
        }
        if (useA)
        {
            var tmp = new GCodeDocument();
            tmp.LoadBaseCommands(GCodeParser.ParseLines(gcode.Split('\n')), "AxisATemp", _ws.Settings.Machine.MaxPwm);
            gcode = RotaryProfileService.TranslateDocumentToFourthAxisA(tmp, (d1 + d2) * 0.5, inDeg);
        }

        double wrapW = RotaryCalculator.ComputeFullWrapWidthMm(d1, overlap);
        _ws.LoadGeneratedGCode(gcode, $"{_ws.Document.JobName} (Rotativo)");
        return new(OkJson(new { fullWrapWidthMm = wrapW, diameterLargeMm = d1, diameterSmallMm = d2, splitStripMm = splitMm, fourthAxisA = useA }),
            $"Transformação rotativa aplicada (D={d1:0.#}/{d2:0.#}mm, FullWrap={wrapW:0.#}mm)");
    }

    private ToolExecutionOutcome ExecGenerateBox(Dictionary<string, JsonElement> args)
    {
        var style = Enum.TryParse<BoxStyle>(GetStr(args, "style"), true, out var s) ? s : BoxStyle.OpenTop;
        var req = new BoxGeneratorRequest
        {
            Style = style,
            InnerWidthMm = GetDouble(args, "inner_width_mm", 100.0),
            InnerDepthMm = GetDouble(args, "inner_depth_mm", 70.0),
            InnerHeightMm = GetDouble(args, "inner_height_mm", 50.0),
            MaterialThicknessMm = GetDouble(args, "thickness_mm", 3.0),
            FingerWidthMm = GetDouble(args, "finger_width_mm", 10.0),
            KerfMm = GetDouble(args, "kerf_mm", 0.12),
            DividerCols = GetInt(args, "divider_cols", 0),
            DividerRows = GetInt(args, "divider_rows", 0),
            IncludeLabels = GetBool(args, "include_labels", false),
            CutSpeedMmMin = GetInt(args, "cut_speed", 220),
            CutPowerPct = GetInt(args, "cut_power_pct", 95),
            Passes = GetInt(args, "passes", 1),
            MaxPwm = _ws.Settings.Machine.MaxPwm
        };
        var res = BoxFingerJointGenerator.Generate(req);
        _ws.LoadGeneratedGCode(res.GCode, $"Caixa {style} ({req.InnerWidthMm:0}x{req.InnerDepthMm:0}x{req.InnerHeightMm:0}mm)");
        return new(OkJson(new { res.PanelCount, res.TotalLayoutWidthMm, res.TotalLayoutHeightMm, res.PanelNames }),
            $"Caixa Finger-Joint gerada ({res.PanelCount} painéis)");
    }

    private ToolExecutionOutcome ExecGenerateLivingHinge(Dictionary<string, JsonElement> args)
    {
        var pattern = Enum.TryParse<LivingHingePattern>(GetStr(args, "pattern"), true, out var p) ? p : LivingHingePattern.StraightInterleaved;
        var req = new LivingHingeRequest
        {
            Pattern = pattern,
            WidthMm = GetDouble(args, "width_mm", 80.0),
            HeightMm = GetDouble(args, "height_mm", 60.0),
            MaterialThicknessMm = GetDouble(args, "thickness_mm", 3.0),
            MaterialKind = GetStr(args, "material") ?? "MDF",
            PitchMm = GetDouble(args, "pitch_mm", 3.0),
            CutLengthMm = GetDouble(args, "cut_length_mm", 16.0),
            BridgeMm = GetDouble(args, "bridge_mm", 3.0),
            TargetBendRadiusMm = GetDouble(args, "target_bend_radius_mm", 25.0),
            MaxPwm = _ws.Settings.Machine.MaxPwm
        };
        var res = LivingHingeGenerator.Generate(req);
        _ws.LoadGeneratedGCode(res.GCode, $"Living Hinge ({pattern})");
        return new(OkJson(new { res.MinBendRadiusMm, res.IsBendRadiusSafe, res.WarningMessage, res.CutSegmentCount }),
            $"Dobradiça flexível gerada (Rmin={res.MinBendRadiusMm:0.#}mm)");
    }

    private ToolExecutionOutcome ExecGenerateJigsaw(Dictionary<string, JsonElement> args)
    {
        var b = _ws.Document.DrawingBounds;
        var req = new JigsawRequest
        {
            WidthMm = GetDouble(args, "width_mm", b.IsValid ? b.Width : 120.0),
            HeightMm = GetDouble(args, "height_mm", b.IsValid ? b.Height : 90.0),
            Rows = GetInt(args, "rows", 4),
            Cols = GetInt(args, "cols", 5),
            OffsetXMm = GetDouble(args, "offset_x_mm", b.IsValid ? b.MinX : 0.0),
            OffsetYMm = GetDouble(args, "offset_y_mm", b.IsValid ? b.MinY : 0.0),
            Seed = GetInt(args, "seed", 42),
            MaxPwm = _ws.Settings.Machine.MaxPwm
        };
        var gcode = PuzzleAndMandalaGenerator.GenerateJigsawGCode(req);
        _ws.LoadGeneratedGCode(gcode, $"Quebra-Cabeça {req.Cols}x{req.Rows}");
        return new(OkJson(new { rows = req.Rows, cols = req.Cols, pieces = req.Rows * req.Cols }),
            $"Quebra-cabeça {req.Cols}x{req.Rows} gerado");
    }

    private ToolExecutionOutcome ExecGenerateInlay(Dictionary<string, JsonElement> args)
    {
        var b = _ws.Document.DrawingBounds;
        var polys = _ws.Document.CutAroundPolygons.Count > 0
            ? _ws.Document.CutAroundPolygons.Select(p => p.ToList()).ToList()
            : (b.IsValid ? new List<List<(double X, double Y)>> { FramingGenerator.BuildBoundingBoxPoly(b) } : new());
        if (polys.Count == 0)
            return new(ErrJson("Carregue uma peça ou gere um contorno antes do Auto-Inlay."), "Sem geometria");

        var res = InlayGenerator.Generate(new InlayRequest
        {
            Polygons = polys,
            KerfMm = GetDouble(args, "kerf_mm", 0.15),
            ToleranceMm = GetDouble(args, "tolerance_mm", 0.0),
            MirrorMaleInsert = GetBool(args, "mirror_male", true),
            IncludePocketFillOnFemale = GetBool(args, "pocket_fill", false),
            MaxPwm = _ws.Settings.Machine.MaxPwm
        });
        _ws.LoadGeneratedGCode(res.CombinedGCode, "Auto-Inlay (Marchetaria)");
        return new(OkJson(new { generated = true, femaleCount = res.FemalePolygons.Count, maleCount = res.MalePolygons.Count }),
            "Par Auto-Inlay (base fêmea + inserto macho) gerado");
    }

    private ToolExecutionOutcome ExecGenerateBatchCode(Dictionary<string, JsonElement> args)
    {
        var kind = (GetStr(args, "kind") ?? "qr").Trim().ToLowerInvariant();
        double x = GetDouble(args, "origin_x_mm", 10.0);
        double y = GetDouble(args, "origin_y_mm", 10.0);
        double size = GetDouble(args, "size_mm", 35.0);
        int speed = GetInt(args, "speed_mm_min", 2400);
        int power = GetInt(args, "power_pct", 55);
        string gcode;

        if (kind == "pix")
        {
            var payload = BatchCodeGenerator.BuildPixPayload(GetStr(args, "pix_key") ?? "", GetStr(args, "merchant_name") ?? "LOJA", GetStr(args, "merchant_city") ?? "BRASIL", null);
            gcode = BatchCodeGenerator.GenerateVectorQrGCode(payload, x, y, size, speed, power, _ws.Settings.Machine.MaxPwm);
        }
        else if (kind == "wifi")
        {
            var payload = BatchCodeGenerator.BuildWifiPayload(GetStr(args, "ssid") ?? "", GetStr(args, "password") ?? "");
            gcode = BatchCodeGenerator.GenerateVectorQrGCode(payload, x, y, size, speed, power, _ws.Settings.Machine.MaxPwm);
        }
        else if (kind == "barcode")
        {
            gcode = BatchCodeGenerator.GenerateCode128BarcodeGCode(GetStr(args, "payload") ?? "0001", x, y, size, GetDouble(args, "height_mm", 18.0), speed, power, _ws.Settings.Machine.MaxPwm, true);
        }
        else
        {
            gcode = BatchCodeGenerator.GenerateVectorQrGCode(GetStr(args, "payload") ?? "https://laseria.local", x, y, size, speed, power, _ws.Settings.Machine.MaxPwm);
        }

        _ws.LoadGeneratedGCode(gcode, $"Código {kind.ToUpperInvariant()} ({size:0}mm)");
        return new(OkJson(new { kind, sizeMm = size }), $"Código vetorial ({kind}) gerado");
    }

    private ToolExecutionOutcome ExecSplitPassThrough(Dictionary<string, JsonElement> args)
    {
        if (_ws.Document.IsEmpty)
            return new(ErrJson("Mesa vazia para fatiar em Pass-Through."), "Mesa vazia");
        double bedH = GetDouble(args, "usable_bed_height_mm", _ws.Settings.Machine.BedHeightMm);
        var res = PassThroughSplitter.Split(_ws.Document, bedH, GetDouble(args, "margin_mm", 10.0), 35, _ws.Settings.Machine.MaxPwm);
        return new(OkJson(new { res.SectionCount, res.SectionHeightMm, sections = res.Sections.Select(s => new { s.Index, s.SourceMinYMm, s.SourceMaxYMm, s.SegmentCount }) }),
            $"Projeto fatiado em {res.SectionCount} seções Pass-Through");
    }

    private ToolExecutionOutcome ExecGetMaintenanceStatus()
    {
        var meter = _hourMeter ?? new LaserHourMeterService();
        var status = meter.GetStatus();
        return new(OkJson(status), $"Horímetro: {status.TotalWeightedHours:0.2}h ponderadas ({(status.HasDueAlerts ? "alertas pendentes" : "em dia")})");
    }
}
