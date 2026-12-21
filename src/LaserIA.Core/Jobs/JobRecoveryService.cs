using System.Globalization;
using System.Text;
using System.Text.Json;
using LaserIA.Core.GCode;

namespace LaserIA.Core.Jobs;

public sealed class JobCheckpoint
{
    public string JobName { get; set; } = string.Empty;
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public int LastCompletedLine { get; set; }
    public int TotalLines { get; set; }
    public bool CanResume { get; set; }
    public string Status { get; set; } = "Running"; // Running | Cancelled | Error | Completed
    public double EstimatedSeconds { get; set; }
    public List<string> Lines { get; set; } = new();
}

public sealed class JobRecoveryService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false, PropertyNameCaseInsensitive = true };

    private readonly string _filePath;
    private readonly object _gate = new();
    private JobCheckpoint? _current;
    private int _lastPersistedLine;
    private DateTime _lastPersistedUtc = DateTime.MinValue;

    public string FilePath => _filePath;

    public JobRecoveryService(string? customDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaserIA")
            : customDirectory;
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "last_job.json");
        LoadFromDisk();
    }

    private void LoadFromDisk()
    {
        if (!File.Exists(_filePath)) return;
        try
        {
            var cp = JsonSerializer.Deserialize<JobCheckpoint>(File.ReadAllText(_filePath, Encoding.UTF8), JsonOpts);
            if (cp != null && cp.Lines.Count > 0)
            {
                if (cp.Status == "Running" && cp.LastCompletedLine < cp.TotalLines)
                    cp.CanResume = true;
                _current = cp;
            }
        }
        catch { }
    }

    public void SaveStart(string jobName, IEnumerable<string> lines, TimeSpan estimatedDuration)
    {
        lock (_gate)
        {
            var list = lines
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith(';'))
                .ToList();
            if (list.Count == 0) return;

            _current = new JobCheckpoint
            {
                JobName = string.IsNullOrWhiteSpace(jobName) ? "Trabalho Laser" : jobName.Trim(),
                SavedUtc = DateTime.UtcNow,
                LastCompletedLine = 0,
                TotalLines = list.Count,
                CanResume = false,
                Status = "Running",
                EstimatedSeconds = Math.Max(0, estimatedDuration.TotalSeconds),
                Lines = list
            };
            _lastPersistedLine = 0;
            _lastPersistedUtc = DateTime.UtcNow;
            SaveUnsafe();
        }
    }

    public void UpdateProgress(int completedLines)
    {
        lock (_gate)
        {
            if (_current == null || _current.Status != "Running") return;
            _current.LastCompletedLine = Math.Clamp(completedLines, 0, _current.TotalLines);
            _current.SavedUtc = DateTime.UtcNow;

            var now = DateTime.UtcNow;
            if (completedLines - _lastPersistedLine >= 50 || (now - _lastPersistedUtc).TotalSeconds >= 2.0)
            {
                _lastPersistedLine = completedLines;
                _lastPersistedUtc = now;
                SaveUnsafe();
            }
        }
    }

    public void MarkFinished(string status, int completedLines)
    {
        lock (_gate)
        {
            if (_current == null) return;
            _current.Status = status;
            _current.LastCompletedLine = Math.Clamp(completedLines, 0, _current.TotalLines);
            _current.SavedUtc = DateTime.UtcNow;
            _current.CanResume = !string.Equals(status, "Completed", StringComparison.OrdinalIgnoreCase) &&
                                 _current.LastCompletedLine < _current.TotalLines &&
                                 _current.Lines.Count > 0;
            SaveUnsafe();
        }
    }

    public JobCheckpoint? LoadCheckpoint()
    {
        lock (_gate)
        {
            if (_current == null) return null;
            return new JobCheckpoint
            {
                JobName = _current.JobName,
                SavedUtc = _current.SavedUtc,
                LastCompletedLine = _current.LastCompletedLine,
                TotalLines = _current.TotalLines,
                CanResume = _current.CanResume,
                Status = _current.Status,
                EstimatedSeconds = _current.EstimatedSeconds,
                Lines = new List<string>(_current.Lines)
            };
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _current = null;
            try { if (File.Exists(_filePath)) File.Delete(_filePath); } catch { }
        }
    }

    public static List<string> BuildResumeLines(IReadOnlyList<string> allLines, int startFromLine1Based)
    {
        if (allLines.Count == 0) return new List<string>();
        int startIdx = Math.Clamp(startFromLine1Based - 1, 0, allLines.Count - 1);
        if (startIdx == 0) return allLines.ToList();

        bool absolute = true;
        bool metric = true;
        double curX = 0, curY = 0, curZ = 0;
        double feed = 0;
        string? laserMode = null;
        double spindleS = 0;
        bool airAssist = false;

        for (int i = 0; i < startIdx; i++)
        {
            var cmd = GCodeParser.ParseLine(allLines[i]);
            if (cmd == null || cmd.IsEmpty) continue;

            if (cmd.G == 90) absolute = true;
            else if (cmd.G == 91) absolute = false;
            else if (cmd.G == 21) metric = true;
            else if (cmd.G == 20) metric = false;

            if (cmd.M == 3) laserMode = "M3";
            else if (cmd.M == 4) laserMode = "M4";
            else if (cmd.M == 5) { laserMode = null; spindleS = 0; }
            else if (cmd.M == 8) airAssist = true;
            else if (cmd.M == 9) airAssist = false;

            if (cmd.F.HasValue && cmd.F.Value > 0) feed = cmd.F.Value;
            if (cmd.S.HasValue) spindleS = cmd.S.Value;

            if (cmd.X.HasValue) curX = absolute ? cmd.X.Value : curX + cmd.X.Value;
            if (cmd.Y.HasValue) curY = absolute ? cmd.Y.Value : curY + cmd.Y.Value;
            if (cmd.Z.HasValue) curZ = absolute ? cmd.Z.Value : curZ + cmd.Z.Value;
        }

        var result = new List<string>(allLines.Count - startIdx + 12)
        {
            $"; === Retomada a partir da linha {startIdx + 1}/{allLines.Count} ===",
            "G90",
            metric ? "G21" : "G20",
            "M5 S0"
        };

        if (feed > 0)
            result.Add($"F{Math.Round(feed).ToString(CultureInfo.InvariantCulture)}");
        if (Math.Abs(curZ) > 1e-4)
            result.Add(string.Format(CultureInfo.InvariantCulture, "G0 Z{0:0.###}", curZ));

        result.Add(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###}", curX, curY));

        if (airAssist)
            result.Add("M8");
        if (laserMode != null)
            result.Add($"{laserMode} S{Math.Round(spindleS).ToString(CultureInfo.InvariantCulture)}");
        if (!absolute)
            result.Add("G91");

        for (int i = startIdx; i < allLines.Count; i++)
            result.Add(allLines[i]);

        return result;
    }

    private void SaveUnsafe()
    {
        if (_current == null) return;
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_current, JsonOpts), Encoding.UTF8);
    }
}
