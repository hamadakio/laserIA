using LaserIA.Cam.Vector;
using LaserIA.Core.Settings;

namespace LaserIA.AI.Agent;

public sealed record MicroCalibrationPlan(
    string GCode,
    VisionCalibrationRequest CalibrationMetadata,
    string Corner,
    double FootprintMm);

public sealed class MaterialScientistService
{
    private readonly VisionAutoCalibrator _calibrator;

    public MaterialScientistService(VisionAutoCalibrator calibrator)
    {
        _calibrator = calibrator;
    }

    public static MicroCalibrationPlan BuildPlan(
        string materialName,
        string corner,
        MachineProfile machine,
        int gridSize = 3,
        int minSpeed = 800,
        int maxSpeed = 3200,
        int minPowerPct = 30,
        int maxPowerPct = 90)
    {
        var req = new MaterialTestGenerator.MicroCalibrationRequest
        {
            MaterialName = string.IsNullOrWhiteSpace(materialName) ? "Material Novo" : materialName.Trim(),
            Corner = string.IsNullOrWhiteSpace(corner) ? "BottomLeft" : corner.Trim(),
            GridSize = Math.Clamp(gridSize, 2, 4),
            TotalSizeMm = 30.0,
            MinSpeed = minSpeed,
            MaxSpeed = maxSpeed,
            MinPowerPct = minPowerPct,
            MaxPowerPct = maxPowerPct,
            BedWidthMm = machine.BedWidthMm,
            BedHeightMm = machine.BedHeightMm,
            MaxPwm = machine.MaxPwm
        };

        string gcode = MaterialTestGenerator.GenerateMicroCalibrationMatrixGCode(req);
        var meta = new VisionCalibrationRequest(
            req.MaterialName, "Engrave", req.GridSize, req.GridSize,
            req.MinSpeed, req.MaxSpeed, req.MinPowerPct, req.MaxPowerPct);
        return new(gcode, meta, req.Corner, req.TotalSizeMm);
    }

    public Task<VisionCalibrationResult> CompleteFromCameraAsync(
        byte[] cameraJpeg,
        VisionCalibrationRequest metadata,
        CancellationToken ct = default) =>
        _calibrator.CalibrateFromImageAsync(cameraJpeg, metadata, ct);
}
