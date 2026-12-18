using LaserIA.Cam.Raster;
using LaserIA.Cam.Vector;
using LaserIA.Core.GCode;
using LaserIA.Core.Layers;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;

namespace LaserIA.AI.Workspace;

public sealed record WorkspaceSnapshotInfo(
    bool HasActiveImage,
    string? ActiveImageName,
    int ImageWidthPx,
    int ImageHeightPx,
    bool HasActiveSvg,
    string? ActiveSvgName,
    List<LaserLayer> Layers,
    RasterJobRequest? LastRasterConfig,
    bool HasJob,
    string JobName,
    int LineCount,
    BoundingBox DrawingBounds,
    BoundingBox TotalBounds,
    TimeSpan EstimatedDuration,
    CutAroundConfig CutAround,
    bool CameraHasFrame,
    bool CameraIsCalibrated);

public interface IWorkspaceContext
{
    AppSettings Settings { get; }
    MachineController Machine { get; }
    GCodeDocument Document { get; }

    WorkspaceSnapshotInfo GetSnapshotInfo();
    byte[]? GetActiveImageBytes();
    byte[]? GetLatestCameraBedJpeg();

    void ApplyPhotoOptionsAndRefresh(PhotoStudioOptions opts);
    RasterBuildResult BuildImageEngraving(RasterJobRequest req, bool preserveCutAround = true);
    SvgImportResult ConfigureSvgLayers(List<LaserLayer> updatedLayers);
    void ApplyCutAround(CutAroundConfig config);
    void DisableCutAround();
    void PositionOrTransformJob(
        double? moveToX, double? moveToY,
        bool centerOnBed, bool resetToOrigin,
        double? translateDx, double? translateDy,
        double? rotateDeg, double? scaleFactor,
        double? targetWidthMm = null, double? targetHeightMm = null,
        bool keepAspectRatio = true);
    void LoadGeneratedGCode(string gcode, string jobName);
    void LoadGeneratedCommands(IEnumerable<GCodeCommand> commands, string jobName);
    void ClearWorkspace();
    string ExportGCodeToFile(string? fileName);
}
