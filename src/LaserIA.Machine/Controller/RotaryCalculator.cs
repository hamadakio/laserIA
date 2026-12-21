using System.Globalization;

namespace LaserIA.Machine.Controller;

public enum RotaryMechanism
{
    Roller = 0,
    Chuck = 1
}

public sealed record RotarySetupResult(
    RotaryMechanism Mechanism,
    double ObjectCircumferenceMm,
    double RecommendedYStepsPerMm,
    double OriginalYStepsPerMm,
    string Test360GCode);

public static class RotaryCalculator
{
    public static double ComputeFullWrapWidthMm(double diameterMm, double overlapMm = 0.15)
    {
        diameterMm = Math.Clamp(diameterMm, 5.0, 500.0);
        overlapMm = double.IsFinite(overlapMm) ? Math.Clamp(overlapMm, 0.0, 2.0) : 0.15;
        return Math.Round(Math.PI * diameterMm + overlapMm, 3);
    }

    public static RotarySetupResult Calculate(
        RotaryMechanism mechanism,
        double objectDiameterMm,
        double rollerDiameterMm,
        double motorStepsPerRev,
        double gearRatio,
        double originalYStepsPerMm)
    {
        objectDiameterMm = Math.Clamp(objectDiameterMm, 5.0, 500.0);
        rollerDiameterMm = Math.Clamp(rollerDiameterMm, 5.0, 200.0);
        motorStepsPerRev = Math.Clamp(motorStepsPerRev, 200.0, 51200.0);
        gearRatio = Math.Clamp(gearRatio, 0.1, 50.0);

        double objCirc = Math.PI * objectDiameterMm;
        double newStepsPerMm = mechanism == RotaryMechanism.Roller
            ? (motorStepsPerRev * gearRatio) / (Math.PI * rollerDiameterMm)
            : (motorStepsPerRev * gearRatio) / objCirc;

        newStepsPerMm = Math.Round(newStepsPerMm, 3);
        var testGCode = string.Format(
            CultureInfo.InvariantCulture,
            "; Teste de rotação 360 graus (circunferência {0:0.2} mm)\nG91\nG0 Y{0:0.3} F1500\nG90",
            objCirc);

        return new RotarySetupResult(mechanism, Math.Round(objCirc, 2), newStepsPerMm, originalYStepsPerMm, testGCode);
    }
}
