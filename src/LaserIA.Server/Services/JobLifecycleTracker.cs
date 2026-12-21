using LaserIA.Core.GCode;
using LaserIA.Core.Jobs;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;

namespace LaserIA.Server.Services;

public sealed class JobLifecycleTracker
{
    private readonly JobHistoryService _history;
    private readonly JobRecoveryService _recovery;
    private readonly LaserHourMeterService _hourMeter;
    private readonly NotificationService _notifications;
    private readonly AppSettings _settings;
    private DateTime _currentStartedUtc = DateTime.UtcNow;
    private double _currentEstimatedSec;
    private double _currentAreaCm2;
    private double _currentCost;
    private string _currentCurrency = "R$";

    public JobLifecycleTracker(
        JobHistoryService history,
        JobRecoveryService recovery,
        LaserHourMeterService hourMeter,
        NotificationService notifications,
        AppSettings settings)
    {
        _history = history;
        _recovery = recovery;
        _hourMeter = hourMeter;
        _notifications = notifications;
        _settings = settings;
    }

    public void Attach(MachineController machine, WorkspaceStateService ws)
    {
        bool wasRunning = false;

        machine.JobProgressUpdated += p =>
        {
            if (p.IsRunning && !wasRunning)
            {
                wasRunning = true;
                _currentStartedUtc = DateTime.UtcNow;
                var est = JobCostCalculator.Calculate(ws.Document, _settings.Machine);
                _currentEstimatedSec = ws.Document.EstimatedDuration.TotalSeconds;
                _currentAreaCm2 = est.AreaCm2;
                _currentCost = est.TotalCost;
                _currentCurrency = est.CurrencySymbol;
                _recovery.SaveStart(p.JobName, machine.GetActiveJobLinesSnapshot(), ws.Document.EstimatedDuration);
            }
            else if (p.IsRunning)
            {
                _recovery.UpdateProgress(p.CompletedLines);
            }
        };

        machine.JobFinished += ev =>
        {
            wasRunning = false;
            _recovery.MarkFinished(ev.Status, ev.CompletedLines);

            _history.Record(new JobHistoryEntry
            {
                JobName = string.IsNullOrWhiteSpace(ev.JobName) ? "Trabalho Laser" : ev.JobName,
                StartedUtc = _currentStartedUtc,
                FinishedUtc = DateTime.UtcNow,
                Status = ev.Status,
                CompletedLines = ev.CompletedLines,
                TotalLines = ev.TotalLines,
                EstimatedSeconds = Math.Round(_currentEstimatedSec, 1),
                ActualSeconds = Math.Round(ev.Elapsed.TotalSeconds, 1),
                AreaCm2 = _currentAreaCm2,
                EstimatedCost = _currentCost,
                CurrencySymbol = _currentCurrency,
                ReturnedToOrigin = ev.ReturnedToOrigin
            });

            var newAlerts = _hourMeter.RecordJobUsage(ws.Document, ev.CompletedLines, ev.TotalLines, ev.Elapsed);
            foreach (var alert in newAlerts)
            {
                _ = _notifications.SendCriticalAlertAsync(
                    "LaserIA — Manutenção Preventiva",
                    $"Tarefa pendente: {alert.Title} ({alert.HoursSinceReset:0.1}h / {alert.IntervalHours:0.1}h ponderadas).");
            }
        };
    }
}
