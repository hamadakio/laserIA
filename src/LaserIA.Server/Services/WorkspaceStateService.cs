using System.Text.Json;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using LaserIA.Core.Materials;
using LaserIA.Core.Projects;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;

namespace LaserIA.Server.Services;

public sealed class WorkspaceStateService : IWorkspaceContext
{
    private readonly object _lock = new();
    private readonly CameraStateService _camera;

    private byte[]? _activeImageBytes;
    private string? _activeImageName;
    private int _imgWidthPx;
    private int _imgHeightPx;
    private RasterJobRequest? _lastRasterConfig;
    private double _userRotationDeg;

    private string? _activeVectorText;
    private string? _activeVectorName;
    private bool _isDxf;
    private List<LaserLayer> _layers = LaserLayer.CreateDefaults();

    public AppSettings Settings { get; }
    public MachineController Machine { get; }
    public GCodeDocument Document { get; } = new();
    public JigPreset? ActiveJig { get; private set; }

    public event Action? WorkspaceChanged;

    public WorkspaceStateService(AppSettings settings, MachineController machine, CameraStateService camera)
    {
        Settings = settings;
        Machine = machine;
        _camera = camera;
    }

    public void SetActiveJig(JigPreset? jig)
    {
        lock (_lock)
            ActiveJig = jig?.Clone();
        WorkspaceChanged?.Invoke();
    }

    public void SaveSettings() => Settings.Save();

    public WorkspaceSnapshotInfo GetSnapshotInfo()
    {
        lock (_lock)
        {
            var camStatus = _camera.GetStatus(Settings.ServerPort);
            return new WorkspaceSnapshotInfo(
                _activeImageBytes != null,
                _activeImageName,
                _imgWidthPx,
                _imgHeightPx,
                !string.IsNullOrWhiteSpace(_activeVectorText),
                _activeVectorName,
                _layers.Select(l => l.Clone()).ToList(),
                _lastRasterConfig,
                !Document.IsEmpty,
                Document.JobName,
                Document.LineCount,
                Document.DrawingBounds,
                Document.TotalBounds,
                Document.EstimatedDuration,
                Document.CutAroundConfig.Clone(),
                camStatus.HasFrame,
                camStatus.IsCalibrated,
                ActiveJig?.Clone());
        }
    }

    public byte[]? GetActiveImageBytes() { lock (_lock) return _activeImageBytes; }
    public byte[]? GetLatestCameraBedJpeg() => _camera.GetBestBedViewJpeg();

    public void LoadActiveImage(byte[] imageBytes, string fileName, bool autoBuildInitialEngraving = true)
    {
        var (w, h) = PhotoStudioProcessor.GetImageDimensions(imageBytes);
        lock (_lock)
        {
            _activeImageBytes = imageBytes;
            _activeImageName = fileName;
            _imgWidthPx = w;
            _imgHeightPx = h;
            _activeVectorText = null;
            _activeVectorName = null;
            // Reset raster config & rotation for every newly uploaded image so stale settings never bleed across jobs
            _lastRasterConfig = new RasterJobRequest { MaxPwm = Settings.Machine.MaxPwm };
            _userRotationDeg = 0.0;
        }

        if (autoBuildInitialEngraving)
        {
            var req = (_lastRasterConfig ?? new RasterJobRequest()).CloneForInit(Settings.Machine.MaxPwm);
            BuildImageEngraving(req, preserveCutAround: false);
        }
        else
        {
            WorkspaceChanged?.Invoke();
        }
    }

    public byte[]? GetActiveImagePreviewPng()
    {
        byte[]? bytes;
        PhotoStudioOptions opts;
        lock (_lock)
        {
            bytes = _activeImageBytes;
            opts = (_lastRasterConfig?.PhotoOptions ?? new PhotoStudioOptions()).Clone();
        }
        if (bytes == null) return null;
        return PhotoStudioProcessor.ProcessToPreviewPng(bytes, opts);
    }

    public void ApplyPhotoOptionsAndRefresh(PhotoStudioOptions opts)
    {
        RasterJobRequest req;
        lock (_lock)
        {
            if (_activeImageBytes == null)
                throw new InvalidOperationException("Nenhuma imagem carregada no momento.");
            _lastRasterConfig ??= new RasterJobRequest { MaxPwm = Settings.Machine.MaxPwm };
            _lastRasterConfig.PhotoOptions = opts.Clone();
            req = _lastRasterConfig;
        }
        BuildImageEngraving(req, preserveCutAround: true);
    }

    public RasterBuildResult BuildImageEngraving(RasterJobRequest req, bool preserveCutAround = true)
    {
        byte[]? imgBytes;
        CutAroundConfig? prevCut = null;
        lock (_lock)
        {
            imgBytes = _activeImageBytes ?? throw new InvalidOperationException("Nenhuma imagem raster carregada.");
            req.MaxPwm = Settings.Machine.MaxPwm;
            if (preserveCutAround && Document.HasCutAround)
                prevCut = Document.CutAroundConfig.Clone();
            _lastRasterConfig = req;
        }

        var result = RasterGCodeGenerator.Generate(imgBytes, req);
        bool isVectorCut = req.Tool is RasterToolMode.Vectorize or RasterToolMode.Centerline &&
                           string.Equals(req.LaserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase);
        var colorHex = isVectorCut ? "#F97316" : "#38BDF8";
        var cmds = GCodeParser.ParseLines(result.GCode.Split('\n'), isVectorCut ? "CUT" : "C01", colorHex, GCodeStepKind.Engraving);
        var name = _activeImageName ?? "Imagem Raster";

        lock (_lock)
        {
            Document.LoadBaseCommands(cmds, name, Settings.Machine.MaxPwm);
            if (Math.Abs(_userRotationDeg) > 1e-4)
            {
                Document.RotateDegrees(_userRotationDeg, Settings.Machine.MaxPwm);
                Document.MoveOriginTo(req.OffsetXMm, req.OffsetYMm, Settings.Machine.MaxPwm);
            }
            if (prevCut != null)
                CutAroundGenerator.ApplyToDocument(Document, prevCut, Settings.Machine.MaxPwm);
        }

        WorkspaceChanged?.Invoke();
        return result;
    }

    public SvgImportResult LoadVectorFile(string content, string fileName, bool isDxf, double? targetWidthMm = null)
    {
        var result = isDxf
            ? DxfImporter.Import(content, Settings.Machine.MaxPwm)
            : SvgImporter.Import(content, null, Settings.Machine.MaxPwm, targetWidthMm);

        lock (_lock)
        {
            _activeVectorText = content;
            _activeVectorName = fileName;
            _isDxf = isDxf;
            _activeImageBytes = null;
            _activeImageName = null;
            _layers = result.Layers.Select(l => l.Clone()).ToList();
            _userRotationDeg = 0.0;
            Document.LoadBaseCommands(result.Commands, fileName, Settings.Machine.MaxPwm);
        }

        WorkspaceChanged?.Invoke();
        return result;
    }

    public SvgImportResult ConfigureSvgLayers(List<LaserLayer> updatedLayers)
    {
        string? vecText;
        string? vecName;
        bool isDxf;
        lock (_lock)
        {
            vecText = _activeVectorText;
            vecName = _activeVectorName;
            isDxf = _isDxf;
            if (string.IsNullOrWhiteSpace(vecText))
                throw new InvalidOperationException("Nenhum SVG/DXF carregado.");
            _layers = updatedLayers.Select(l => l.Clone()).ToList();
        }

        var result = isDxf
            ? DxfImporter.Import(vecText, Settings.Machine.MaxPwm)
            : SvgImporter.Import(vecText, updatedLayers, Settings.Machine.MaxPwm);

        lock (_lock)
        {
            _layers = result.Layers.Select(l => l.Clone()).ToList();
            Document.LoadBaseCommands(result.Commands, vecName ?? "Vetor", Settings.Machine.MaxPwm);
        }

        WorkspaceChanged?.Invoke();
        return result;
    }

    public void ApplyCutAround(CutAroundConfig config)
    {
        lock (_lock)
        {
            CutAroundGenerator.ApplyToDocument(Document, config, Settings.Machine.MaxPwm);
        }
        WorkspaceChanged?.Invoke();
    }

    public void DisableCutAround()
    {
        lock (_lock)
        {
            Document.ClearCutAround(Settings.Machine.MaxPwm);
        }
        WorkspaceChanged?.Invoke();
    }

    public void PositionOrTransformJob(
        double? moveToX, double? moveToY,
        bool centerOnBed, bool resetToOrigin,
        double? translateDx, double? translateDy,
        double? rotateDeg, double? scaleFactor,
        double? targetWidthMm = null, double? targetHeightMm = null,
        bool keepAspectRatio = true)
    {
        lock (_lock)
        {
            if (Document.IsEmpty) return;
            var prevBounds = Document.EngravingBounds.IsValid ? Document.EngravingBounds : Document.DrawingBounds;
            bool didScale = targetWidthMm.HasValue || targetHeightMm.HasValue || scaleFactor.HasValue;
            CutAroundConfig? prevCut = Document.HasCutAround ? Document.CutAroundConfig.Clone() : null;
            bool hasRaster = _activeImageBytes != null && _lastRasterConfig != null;

            if (targetWidthMm.HasValue || targetHeightMm.HasValue)
                Document.ResizeToDimensions(targetWidthMm, targetHeightMm, Settings.Machine.MaxPwm, keepAspectRatio);
            if (scaleFactor.HasValue)
                Document.ScaleUniform(scaleFactor.Value, Settings.Machine.MaxPwm);
            if (rotateDeg.HasValue && Math.Abs(rotateDeg.Value) > 1e-4)
            {
                Document.RotateDegrees(rotateDeg.Value, Settings.Machine.MaxPwm);
                _userRotationDeg = (_userRotationDeg + rotateDeg.Value) % 360.0;
            }
            if (centerOnBed)
                Document.CenterOnBed(Settings.Machine.BedWidthMm, Settings.Machine.BedHeightMm, Settings.Machine.MaxPwm);
            if (resetToOrigin)
                Document.ResetToOrigin(Settings.Machine.MaxPwm);
            if (moveToX.HasValue || moveToY.HasValue)
            {
                var b = Document.DrawingBounds;
                Document.MoveOriginTo(moveToX ?? b.MinX, moveToY ?? b.MinY, Settings.Machine.MaxPwm);
            }
            if (translateDx.HasValue || translateDy.HasValue)
                Document.Translate(translateDx ?? 0, translateDy ?? 0, Settings.Machine.MaxPwm);

            // Keep _lastRasterConfig synced with user placement & size so reconfiguring never resets position or dimensions
            var newBounds = Document.EngravingBounds.IsValid ? Document.EngravingBounds : Document.DrawingBounds;
            if (_lastRasterConfig != null && newBounds.IsValid)
            {
                _lastRasterConfig.OffsetXMm = newBounds.MinX;
                _lastRasterConfig.OffsetYMm = newBounds.MinY;
                if (Math.Abs(_userRotationDeg) < 1e-4)
                {
                    _lastRasterConfig.WidthMm = newBounds.Width;
                    _lastRasterConfig.HeightMm = newBounds.Height;
                }
                else if (prevBounds.IsValid && prevBounds.Width > 0.01 && prevBounds.Height > 0.01 && didScale)
                {
                    double sx = newBounds.Width / prevBounds.Width;
                    double sy = newBounds.Height / prevBounds.Height;
                    if (_lastRasterConfig.WidthMm > 0) _lastRasterConfig.WidthMm *= sx;
                    if (_lastRasterConfig.HeightMm > 0) _lastRasterConfig.HeightMm *= sy;
                }
            }

            if (didScale && hasRaster)
            {
                // Regenerate crisp full-density raster scanlines at the new physical size instead of stretching sparse lines
                var req = _lastRasterConfig!;
                req.MaxPwm = Settings.Machine.MaxPwm;
                var result = RasterGCodeGenerator.Generate(_activeImageBytes!, req);
                bool isVectorCut = req.Tool is RasterToolMode.Vectorize or RasterToolMode.Centerline &&
                                   string.Equals(req.LaserMode?.Trim(), "M3", StringComparison.OrdinalIgnoreCase);
                var colorHex = isVectorCut ? "#F97316" : "#38BDF8";
                var cmds = GCodeParser.ParseLines(result.GCode.Split('\n'), isVectorCut ? "CUT" : "C01", colorHex, GCodeStepKind.Engraving);
                var name = _activeImageName ?? "Imagem Raster";

                Document.LoadBaseCommands(cmds, name, Settings.Machine.MaxPwm);
                if (Math.Abs(_userRotationDeg) > 1e-4)
                    Document.RotateDegrees(_userRotationDeg, Settings.Machine.MaxPwm);
                if (newBounds.IsValid)
                    Document.MoveOriginTo(newBounds.MinX, newBounds.MinY, Settings.Machine.MaxPwm);
                if (prevCut != null)
                    CutAroundGenerator.ApplyToDocument(Document, prevCut, Settings.Machine.MaxPwm);
            }
            else if (didScale && prevCut != null)
            {
                CutAroundGenerator.ApplyToDocument(Document, prevCut, Settings.Machine.MaxPwm);
            }
        }

        WorkspaceChanged?.Invoke();
    }

    public void LoadGeneratedGCode(string gcode, string jobName)
    {
        lock (_lock)
        {
            _userRotationDeg = 0.0;
            Document.LoadFromText(gcode, jobName, Settings.Machine.MaxPwm);
        }
        WorkspaceChanged?.Invoke();
    }

    public void LoadGeneratedCommands(IEnumerable<GCodeCommand> commands, string jobName)
    {
        lock (_lock)
        {
            _userRotationDeg = 0.0;
            Document.LoadBaseCommands(commands, jobName, Settings.Machine.MaxPwm);
        }
        WorkspaceChanged?.Invoke();
    }

    public void ClearWorkspace()
    {
        lock (_lock)
        {
            _activeImageBytes = null;
            _activeImageName = null;
            _activeVectorText = null;
            _activeVectorName = null;
            _userRotationDeg = 0.0;
            Document.Clear();
        }
        WorkspaceChanged?.Invoke();
    }

    public string ExportGCodeToFile(string? fileName)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LaserIA_GCodes");
        Directory.CreateDirectory(dir);
        var cleanName = string.IsNullOrWhiteSpace(fileName)
            ? $"LaserIA_{DateTime.Now:yyyyMMdd_HHmmss}.nc"
            : Path.GetFileName(fileName);
        if (!cleanName.EndsWith(".nc", StringComparison.OrdinalIgnoreCase) && !cleanName.EndsWith(".gcode", StringComparison.OrdinalIgnoreCase))
            cleanName += ".nc";
        var full = Path.Combine(dir, cleanName);
        File.WriteAllText(full, Document.ExportGCodeText(
            Settings.Machine.ReturnToOriginOnJobComplete,
            Settings.Machine.ReturnOriginXMm,
            Settings.Machine.ReturnOriginYMm));
        return full;
    }

    public LaserProjectPackage ExportProjectPackage()
    {
        lock (_lock)
        {
            var pkg = new LaserProjectPackage
            {
                Version = 1,
                SavedUtc = DateTime.UtcNow,
                JobName = Document.JobName,
                ActiveImageName = _activeImageName,
                ActiveImageBase64 = _activeImageBytes != null ? Convert.ToBase64String(_activeImageBytes) : null,
                ActiveVectorName = _activeVectorName,
                ActiveVectorText = _activeVectorText,
                IsDxf = _isDxf,
                UserRotationDeg = _userRotationDeg,
                Layers = _layers.Select(l => l.Clone()).ToList(),
                CutAroundConfig = Document.HasCutAround ? Document.CutAroundConfig.Clone() : null,
                RasterConfigJson = _lastRasterConfig != null ? JsonSerializer.SerializeToElement(_lastRasterConfig) : null,
                ActiveJigJson = ActiveJig != null ? JsonSerializer.SerializeToElement(ActiveJig) : null,
                RawGCodeText = (_activeImageBytes == null && string.IsNullOrWhiteSpace(_activeVectorText) && !Document.IsEmpty)
                    ? Document.ExportGCodeText()
                    : null
            };
            return pkg;
        }
    }

    public void ImportProjectPackage(LaserProjectPackage pkg)
    {
        if (pkg == null) throw new ArgumentException("Arquivo de projeto inválido.");

        JigPreset? loadedJig = null;
        if (pkg.ActiveJigJson.HasValue && pkg.ActiveJigJson.Value.ValueKind == JsonValueKind.Object)
        {
            try { loadedJig = pkg.ActiveJigJson.Value.Deserialize<JigPreset>(); loadedJig?.ValidateAndClamp(); }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(pkg.ActiveImageBase64))
        {
            var imgBytes = Convert.FromBase64String(pkg.ActiveImageBase64);
            RasterJobRequest? rCfg = null;
            if (pkg.RasterConfigJson.HasValue && pkg.RasterConfigJson.Value.ValueKind == JsonValueKind.Object)
            {
                try { rCfg = pkg.RasterConfigJson.Value.Deserialize<RasterJobRequest>(); }
                catch { }
            }

            LoadActiveImage(imgBytes, pkg.ActiveImageName ?? pkg.JobName, autoBuildInitialEngraving: false);
            lock (_lock)
            {
                _userRotationDeg = pkg.UserRotationDeg;
                ActiveJig = loadedJig;
            }
            BuildImageEngraving(rCfg ?? new RasterJobRequest { MaxPwm = Settings.Machine.MaxPwm }, preserveCutAround: false);
            if (pkg.CutAroundConfig is { Enabled: true })
                ApplyCutAround(pkg.CutAroundConfig.Clone());
            return;
        }

        if (!string.IsNullOrWhiteSpace(pkg.ActiveVectorText))
        {
            var layers = pkg.Layers is { Count: > 0 } ? pkg.Layers : null;
            if (pkg.IsDxf)
            {
                LoadVectorFile(pkg.ActiveVectorText, pkg.ActiveVectorName ?? pkg.JobName, isDxf: true);
            }
            else
            {
                var res = SvgImporter.Import(pkg.ActiveVectorText, layers, Settings.Machine.MaxPwm);
                lock (_lock)
                {
                    _activeVectorText = pkg.ActiveVectorText;
                    _activeVectorName = pkg.ActiveVectorName ?? pkg.JobName;
                    _isDxf = false;
                    _activeImageBytes = null;
                    _activeImageName = null;
                    _layers = res.Layers.Select(l => l.Clone()).ToList();
                    _userRotationDeg = pkg.UserRotationDeg;
                    ActiveJig = loadedJig;
                    Document.LoadBaseCommands(res.Commands, _activeVectorName, Settings.Machine.MaxPwm);
                    if (Math.Abs(_userRotationDeg) > 1e-4)
                        Document.RotateDegrees(_userRotationDeg, Settings.Machine.MaxPwm);
                }
            }
            if (pkg.CutAroundConfig is { Enabled: true })
                ApplyCutAround(pkg.CutAroundConfig.Clone());
            WorkspaceChanged?.Invoke();
            return;
        }

        lock (_lock)
        {
            _activeImageBytes = null;
            _activeImageName = null;
            _activeVectorText = null;
            _activeVectorName = null;
            ActiveJig = loadedJig;
            _userRotationDeg = 0;
            if (!string.IsNullOrWhiteSpace(pkg.RawGCodeText))
                Document.LoadFromText(pkg.RawGCodeText, pkg.JobName, Settings.Machine.MaxPwm);
            else
                Document.Clear();
        }
        WorkspaceChanged?.Invoke();
    }
}

internal static class RasterReqExtensions
{
    public static RasterJobRequest CloneForInit(this RasterJobRequest src, int maxPwm) => new()
    {
        Tool = src.Tool,
        Dithering = src.Dithering,
        QualityLinesPerMm = src.QualityLinesPerMm,
        SpeedMmMin = src.SpeedMmMin,
        MinPowerPct = src.MinPowerPct,
        MaxPowerPct = src.MaxPowerPct,
        LaserMode = src.LaserMode,
        WidthMm = src.WidthMm,
        HeightMm = src.HeightMm,
        OffsetXMm = src.OffsetXMm,
        OffsetYMm = src.OffsetYMm,
        MaxPwm = maxPwm,
        Passes = src.Passes,
        ZStepMm = src.ZStepMm,
        AirAssist = src.AirAssist,
        CrossHatch = src.CrossHatch,
        ReliefMode = src.ReliefMode,
        CleanupPass = src.CleanupPass,
        OverscanMm = src.OverscanMm,
        PhotoOptions = src.PhotoOptions.Clone()
    };
}
