using LaserIA.Core.Settings;

namespace LaserIA.Core.GCode;

public sealed record JobCostEstimate(
    string CurrencySymbol,
    double DurationMinutes,
    double AreaCm2,
    double AreaM2,
    double EnergyKwh,
    double EnergyCost,
    double MaterialCost,
    double MachineTimeCost,
    double TotalCost);

public static class JobCostCalculator
{
    public static JobCostEstimate Calculate(GCodeDocument doc, MachineProfile machine)
    {
        var currency = string.IsNullOrWhiteSpace(machine.CurrencySymbol) ? "R$" : machine.CurrencySymbol.Trim();
        if (doc.IsEmpty)
            return new JobCostEstimate(currency, 0, 0, 0, 0, 0, 0, 0, 0);

        double hours = Math.Max(0.0, doc.EstimatedDuration.TotalHours);
        double durationMin = Math.Round(doc.EstimatedDuration.TotalMinutes, 2);

        var bounds = doc.DrawingBounds.IsValid ? doc.DrawingBounds : doc.TotalBounds;
        double areaMm2 = bounds.IsValid ? Math.Max(0.0, bounds.Width * bounds.Height) : 0.0;
        double areaCm2 = Math.Round(areaMm2 / 100.0, 2);
        double areaM2Raw = areaMm2 / 1_000_000.0;
        double areaM2 = Math.Round(areaM2Raw, 5);

        double energyKwhRaw = hours * (Math.Max(0.0, machine.MachinePowerDrawWatts) / 1000.0);
        double energyKwh = Math.Round(energyKwhRaw, 4);
        double energyCost = Math.Round(energyKwhRaw * Math.Max(0.0, machine.ElectricityCostPerKwh), 2);
        double materialCost = Math.Round(areaM2Raw * Math.Max(0.0, machine.MaterialCostPerM2), 2);
        double machineTimeCost = Math.Round(hours * Math.Max(0.0, machine.MachineHourlyRate), 2);
        double totalCost = Math.Round(energyCost + materialCost + machineTimeCost, 2);

        return new JobCostEstimate(
            currency,
            durationMin,
            areaCm2,
            areaM2,
            energyKwh,
            energyCost,
            materialCost,
            machineTimeCost,
            totalCost);
    }
}
