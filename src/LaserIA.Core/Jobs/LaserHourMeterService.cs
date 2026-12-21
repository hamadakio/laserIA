using System.Text;
using System.Text.Json;
using LaserIA.Core.GCode;

namespace LaserIA.Core.Jobs;

public sealed class MaintenanceTaskState
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public double IntervalWeightedHours { get; set; } = 10.0;
    public double LastResetWeightedHours { get; set; } = 0.0;
    public DateTime? LastResetUtc { get; set; }
    public string? LastNote { get; set; }
}

public sealed class LaserHourMeterData
{
    public double TotalRunHours { get; set; } = 0.0;
    public double TotalLaserOnHours { get; set; } = 0.0;
    public double TotalWeightedHours { get; set; } = 0.0;
    public int JobsRecorded { get; set; } = 0;
    public List<MaintenanceTaskState> Tasks { get; set; } = new();
}

public sealed record MaintenanceTaskAlert(
    string Id,
    string Title,
    double HoursSinceReset,
    double IntervalHours,
    double PercentUsed,
    bool IsDue,
    DateTime? LastResetUtc);

public sealed record MaintenanceStatusSnapshot(
    double TotalRunHours,
    double TotalLaserOnHours,
    double TotalWeightedHours,
    int JobsRecorded,
    List<MaintenanceTaskAlert> Tasks,
    bool HasDueAlerts);

public sealed class LaserHourMeterService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _filePath;
    private readonly object _lock = new();
    private LaserHourMeterData _data = new();

    public LaserHourMeterService(string? customFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFilePath))
        {
            _filePath = customFilePath;
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        else
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "maintenance.json");
        }
        Load();
    }

    /// <summary>
    /// Non-linear wear weighting: low power (30%) weighs ~0.38x, mid (50%) ~0.66x, high (100%) 1.80x.
    /// </summary>
    public static double ComputePowerWeight(double powerFraction01)
    {
        double p = Math.Clamp(powerFraction01, 0.0, 1.0);
        if (p <= 0.001) return 0.0;
        return 0.2 + 1.6 * Math.Pow(p, 1.8);
    }

    public void RecordUsageDirect(TimeSpan runDuration, TimeSpan laserOnDuration, double avgPower01)
    {
        lock (_lock)
        {
            double runH = Math.Max(0.0, runDuration.TotalHours);
            double onH = Math.Max(0.0, laserOnDuration.TotalHours);
            double weight = ComputePowerWeight(avgPower01);
            _data.TotalRunHours += runH;
            _data.TotalLaserOnHours += onH;
            _data.TotalWeightedHours += onH * weight;
            _data.JobsRecorded++;
            SaveUnsafe();
        }
    }

    public List<MaintenanceTaskAlert> RecordJobUsage(GCodeDocument? doc, int completedLines, int totalLines, TimeSpan actualElapsed)
    {
        double ratio = totalLines > 0 ? Math.Clamp(completedLines / (double)totalLines, 0.0, 1.0) : 1.0;
        double laserDist = 0.0, totalDist = 0.0, weightedPowerDist = 0.0;
        if (doc != null)
        {
            foreach (var seg in doc.Segments)
            {
                double len = Math.Sqrt(Math.Pow(seg.X2 - seg.X1, 2) + Math.Pow(seg.Y2 - seg.Y1, 2) + Math.Pow(seg.Z2 - seg.Z1, 2));
                if (len <= 1e-6) continue;
                totalDist += len;
                if (seg.Kind is SegmentKind.Engrave or SegmentKind.Cut && seg.Power01 > 0.005)
                {
                    laserDist += len;
                    weightedPowerDist += len * seg.Power01;
                }
            }
        }

        double laserFraction = totalDist > 1e-4 ? Math.Clamp(laserDist / totalDist, 0.0, 1.0) : 0.7;
        double avgPower = laserDist > 1e-4 ? Math.Clamp(weightedPowerDist / laserDist, 0.0, 1.0) : 0.5;
        var runDur = actualElapsed;
        var laserOnDur = TimeSpan.FromSeconds(actualElapsed.TotalSeconds * laserFraction * ratio);

        var prevDue = GetStatus().Tasks.Where(t => t.IsDue).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RecordUsageDirect(runDur, laserOnDur, avgPower);
        return GetStatus().Tasks.Where(t => t.IsDue && !prevDue.Contains(t.Id)).ToList();
    }

    public MaintenanceStatusSnapshot GetStatus()
    {
        lock (_lock)
        {
            var alerts = _data.Tasks.Select(t =>
            {
                double used = Math.Max(0.0, _data.TotalWeightedHours - t.LastResetWeightedHours);
                double pct = t.IntervalWeightedHours > 0 ? (used / t.IntervalWeightedHours) * 100.0 : 0.0;
                return new MaintenanceTaskAlert(
                    t.Id,
                    t.Title,
                    Math.Round(used, 2),
                    t.IntervalWeightedHours,
                    Math.Round(pct, 1),
                    used >= t.IntervalWeightedHours,
                    t.LastResetUtc);
            }).ToList();

            return new MaintenanceStatusSnapshot(
                Math.Round(_data.TotalRunHours, 3),
                Math.Round(_data.TotalLaserOnHours, 3),
                Math.Round(_data.TotalWeightedHours, 3),
                _data.JobsRecorded,
                alerts,
                alerts.Any(a => a.IsDue));
        }
    }

    public bool ResetTask(string taskId, string? note = null)
    {
        lock (_lock)
        {
            var task = _data.Tasks.FirstOrDefault(t => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase));
            if (task == null) return false;
            task.LastResetWeightedHours = _data.TotalWeightedHours;
            task.LastResetUtc = DateTime.UtcNow;
            task.LastNote = note;
            SaveUnsafe();
            return true;
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            if (File.Exists(_filePath))
            {
                try
                {
                    _data = JsonSerializer.Deserialize<LaserHourMeterData>(File.ReadAllText(_filePath, Encoding.UTF8), JsonOpts) ?? new();
                }
                catch { _data = new(); }
            }

            if (_data.Tasks == null || _data.Tasks.Count == 0)
            {
                _data.Tasks = new List<MaintenanceTaskState>
                {
                    new() { Id = "lens_clean", Title = "Limpeza da Lente", IntervalWeightedHours = 10.0 },
                    new() { Id = "belt_check", Title = "Verificação de Correias", IntervalWeightedHours = 40.0 },
                    new() { Id = "rail_lube", Title = "Lubrificação de Guias / Eixos", IntervalWeightedHours = 50.0 }
                };
                SaveUnsafe();
            }
        }
    }

    private void SaveUnsafe() =>
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_data, JsonOpts), Encoding.UTF8);
}
