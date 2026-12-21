using System.Text;
using System.Text.Json;

namespace LaserIA.Core.Jobs;

public sealed class JobHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string JobName { get; set; } = string.Empty;
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime FinishedUtc { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "Completed"; // Completed | Cancelled | Error
    public int CompletedLines { get; set; }
    public int TotalLines { get; set; }
    public double EstimatedSeconds { get; set; }
    public double ActualSeconds { get; set; }
    public double AreaCm2 { get; set; }
    public double EstimatedCost { get; set; }
    public string CurrencySymbol { get; set; } = "R$";
    public string MaterialNote { get; set; } = string.Empty;
    public bool ReturnedToOrigin { get; set; }
}

public sealed record JobHistoryStats(
    int TotalJobs,
    int CompletedJobs,
    double TotalMinutesRun,
    double TotalAreaCm2,
    double TotalEstimatedCost,
    double TimeCalibrationRatio);

public sealed class JobHistoryService
{
    private const int MaxEntries = 500;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string _filePath;
    private readonly object _gate = new();
    private readonly List<JobHistoryEntry> _entries = new();

    public string FilePath => _filePath;

    public JobHistoryService(string? customDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA")
            : customDirectory;
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "job_history.json");
        Load();
    }

    public void Load()
    {
        lock (_gate)
        {
            _entries.Clear();
            if (!File.Exists(_filePath)) return;
            try
            {
                var loaded = JsonSerializer.Deserialize<List<JobHistoryEntry>>(File.ReadAllText(_filePath, Encoding.UTF8), JsonOpts);
                if (loaded != null) _entries.AddRange(loaded);
            }
            catch { }
        }
    }

    public JobHistoryEntry Record(JobHistoryEntry entry)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
                entry.Id = Guid.NewGuid().ToString("N")[..12];
            _entries.Add(entry);
            while (_entries.Count > MaxEntries)
                _entries.RemoveAt(0);
            SaveUnsafe();
            return entry;
        }
    }

    public List<JobHistoryEntry> GetAll(int limit = 100)
    {
        lock (_gate)
            return _entries.OrderByDescending(e => e.FinishedUtc).Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    public JobHistoryStats GetStats()
    {
        lock (_gate)
        {
            int total = _entries.Count;
            var completed = _entries.Where(e => string.Equals(e.Status, "Completed", StringComparison.OrdinalIgnoreCase)).ToList();
            double totalMin = Math.Round(_entries.Sum(e => Math.Max(0, e.ActualSeconds)) / 60.0, 2);
            double totalArea = Math.Round(completed.Sum(e => Math.Max(0, e.AreaCm2)), 2);
            double totalCost = Math.Round(completed.Sum(e => Math.Max(0, e.EstimatedCost)), 2);

            var validRatios = completed
                .Where(e => e.EstimatedSeconds > 1.0 && e.ActualSeconds > 0.5)
                .Select(e => e.ActualSeconds / e.EstimatedSeconds)
                .ToList();
            double ratio = validRatios.Count > 0 ? Math.Round(validRatios.Average(), 2) : 1.0;

            return new JobHistoryStats(total, completed.Count, totalMin, totalArea, totalCost, ratio);
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveUnsafe();
                return true;
            }
            return false;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            SaveUnsafe();
        }
    }

    private void SaveUnsafe() =>
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_entries, JsonOpts), Encoding.UTF8);
}
