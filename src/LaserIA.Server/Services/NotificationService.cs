using System.Text;
using System.Text.Json;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;

namespace LaserIA.Server.Services;

public sealed class NotificationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly AppSettings _settings;
    private int _lastMilestoneSent = 0;

    public NotificationService(AppSettings settings)
    {
        _settings = settings;
    }

    public void AttachEvents(MachineController machine)
    {
        machine.JobProgressUpdated += p =>
        {
            if (!p.IsRunning)
            {
                _lastMilestoneSent = 0;
                return;
            }
            var cfg = _settings.Notifications;
            if (!cfg.EnableExternalNotifications || cfg.NotifyMilestonePct <= 0) return;
            int step = cfg.NotifyMilestonePct;
            int reached = ((int)(p.Percent / step)) * step;
            if (reached >= step && reached < 100 && reached > _lastMilestoneSent)
            {
                _lastMilestoneSent = reached;
                _ = DispatchSafeAsync(
                    $"LaserIA — {reached}% concluído",
                    $"Trabalho '{p.JobName}': {reached}% ({p.CompletedLines}/{p.TotalLines} linhas). ETA: {p.EstimatedRemaining:mm\\:ss}.",
                    "milestone",
                    "Running",
                    p.JobName);
            }
        };

        machine.JobFinished += ev =>
        {
            _lastMilestoneSent = 0;
            var cfg = _settings.Notifications;
            if (!cfg.EnableExternalNotifications) return;
            if (ev.Status == "Completed" && !cfg.NotifyOnComplete) return;
            if (ev.Status == "Error" && !cfg.NotifyOnAlarm) return;
            if (ev.Status == "Cancelled") return;

            var title = ev.Status == "Completed"
                ? "LaserIA — Trabalho Concluído!"
                : "LaserIA — Erro no Trabalho";
            var originNote = ev.ReturnedToOrigin ? " Laser retornou para 0,0." : string.Empty;
            var msg = ev.Status == "Completed"
                ? $"'{ev.JobName}' finalizado em {ev.Elapsed:mm\\:ss} ({ev.CompletedLines}/{ev.TotalLines} linhas).{originNote}"
                : $"'{ev.JobName}' interrompido com erro: {ev.ErrorMessage}";
            _ = DispatchSafeAsync(title, msg, ev.Status == "Completed" ? "job_completed" : "job_error", ev.Status, ev.JobName);
        };

        machine.AlarmRaised += alarmMsg =>
        {
            var cfg = _settings.Notifications;
            if (!cfg.EnableExternalNotifications || !cfg.NotifyOnAlarm) return;
            _ = DispatchSafeAsync("LaserIA — ALARME!", $"A máquina reportou alarme/erro: {alarmMsg}", "alarm", "Alarm", string.Empty);
        };

        machine.ManualFocusRequired += prompt =>
        {
            _ = DispatchSafeAsync("LaserIA — Ajuste de Foco Manual (23 mm)", prompt.Instruction, "manual_focus", "WaitingManualFocus", string.Empty);
        };
    }

    public async Task SendCriticalAlertAsync(string title, string message)
    {
        if (!_settings.Notifications.EnableExternalNotifications) return;
        await DispatchSafeAsync(title, message, "alarm", "Alarm", string.Empty);
    }

    public async Task<(bool Ok, string Message)> SendTestNotificationAsync(CancellationToken ct = default)
    {
        var cfg = _settings.Notifications;
        cfg.ValidateAndClamp();
        if (string.Equals(cfg.Provider, "None", StringComparison.OrdinalIgnoreCase))
            return (false, "Selecione um provedor (ntfy, Telegram ou Webhook) antes de testar.");

        return await DispatchAsync(
            "LaserIA — Teste de Notificação",
            "Conexão de alertas no celular funcionando perfeitamente! 🚀",
            "test",
            "Idle",
            "Teste",
            ct);
    }

    private async Task DispatchSafeAsync(string title, string message, string eventKind, string status, string jobName)
    {
        try
        {
            await DispatchAsync(title, message, eventKind, status, jobName, CancellationToken.None);
        }
        catch { }
    }

    private async Task<(bool Ok, string Message)> DispatchAsync(
        string title,
        string message,
        string eventKind,
        string status,
        string jobName,
        CancellationToken ct)
    {
        var cfg = _settings.Notifications;
        var provider = (cfg.Provider ?? "Ntfy").Trim();

        if (provider.Equals("Ntfy", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(cfg.NtfyTopic))
                return (false, "Informe o tópico do ntfy (ex: laser-oficina-xyz).");

            var url = $"{cfg.NtfyServerUrl.TrimEnd('/')}/{Uri.EscapeDataString(cfg.NtfyTopic.Trim())}";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(message, Encoding.UTF8, "text/plain")
            };
            req.Headers.TryAddWithoutValidation("Title", title);
            req.Headers.TryAddWithoutValidation("Priority", eventKind is "alarm" or "job_error" ? "high" : "default");
            using var resp = await Http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode
                ? (true, $"Notificação enviada via ntfy ({cfg.NtfyTopic}).")
                : (false, $"ntfy retornou HTTP {(int)resp.StatusCode}.");
        }

        if (provider.Equals("Telegram", StringComparison.OrdinalIgnoreCase))
        {
            var token = cfg.GetTelegramBotToken();
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(cfg.TelegramChatId))
                return (false, "Informe o Bot Token e o Chat ID do Telegram.");

            var url = $"https://api.telegram.org/bot{token}/sendMessage";
            var payload = JsonSerializer.Serialize(new { chat_id = cfg.TelegramChatId, text = $"{title}\n{message}" });
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var resp = await Http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode
                ? (true, "Notificação enviada via Telegram.")
                : (false, $"Telegram retornou HTTP {(int)resp.StatusCode}.");
        }

        if (provider.Equals("Webhook", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(cfg.WebhookUrl))
                return (false, "Informe a URL do Webhook.");

            var payload = JsonSerializer.Serialize(new
            {
                title,
                message,
                content = $"**{title}**\n{message}",
                text = $"{title}\n{message}",
                @event = eventKind,
                status,
                jobName,
                timestampUtc = DateTime.UtcNow
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, cfg.WebhookUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var resp = await Http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode
                ? (true, "Notificação enviada via Webhook.")
                : (false, $"Webhook retornou HTTP {(int)resp.StatusCode}.");
        }

        return (false, "Provedor de notificação desconhecido.");
    }
}
