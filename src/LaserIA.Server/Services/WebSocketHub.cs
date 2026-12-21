using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LaserIA.Camera;
using LaserIA.Machine.Controller;

namespace LaserIA.Server.Services;

public sealed class WebSocketHub
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly List<WebSocket> _clients = new();
    private readonly object _lock = new();

    public void AttachEvents(
        MachineController machine,
        WorkspaceStateService workspace,
        CameraStateService camera)
    {
        machine.TelemetryUpdated += t => _ = BroadcastAsync("telemetry", new
        {
            t.IsConnected,
            t.State,
            t.RawState,
            t.WorkX,
            t.WorkY,
            t.WorkZ,
            t.MachineX,
            t.MachineY,
            t.MachineZ,
            t.FeedRate,
            t.SpindlePower,
            t.FeedOverridePct,
            t.RapidOverridePct,
            t.PowerOverridePct,
            t.AlarmMessage,
            transport = machine.ActiveTransportName
        });
        machine.JobProgressUpdated += p => _ = BroadcastAsync("progress", p);
        machine.JobFinished += ev => _ = BroadcastAsync("job_finished", ev);
        machine.AlarmRaised += msg => _ = BroadcastAsync("alarm", new { message = msg, timestamp = DateTime.UtcNow });
        machine.ManualFocusRequired += prompt => _ = BroadcastAsync("manual_focus_required", prompt);
        machine.ConsoleLineLogged += line => _ = BroadcastAsync("console", new { line });
        workspace.WorkspaceChanged += () => _ = BroadcastAsync("workspace_updated", new { timestamp = DateTime.UtcNow });
        camera.FrameUpdated += () => _ = BroadcastAsync("camera_frame", new { timestamp = DateTime.UtcNow });
    }

    public void AttachSentinel(VisualSafetySentinel sentinel)
    {
        sentinel.AnomalyTriggered += ev => _ = BroadcastAsync("sentinel_alert", new
        {
            ev.Kind,
            ev.ActionTaken,
            ev.Summary,
            ev.TimestampUtc,
            ev.Report
        });
    }

    public async Task HandleConnectionAsync(WebSocket ws, CancellationToken ct)
    {
        lock (_lock) _clients.Add(ws);
        var buf = new byte[1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(buf, ct);
                if (res.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch { }
        finally
        {
            lock (_lock) _clients.Remove(ws);
            try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None); } catch { }
        }
    }

    public async Task BroadcastAsync(string type, object payload)
    {
        List<WebSocket> snapshot;
        lock (_lock)
        {
            if (_clients.Count == 0) return;
            snapshot = _clients.Where(c => c.State == WebSocketState.Open).ToList();
        }

        if (snapshot.Count == 0) return;
        var json = JsonSerializer.Serialize(new { type, payload }, JsonOpts);
        var bytes = Encoding.UTF8.GetBytes(json);

        foreach (var client in snapshot)
        {
            try
            {
                await client.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch
            {
                lock (_lock) _clients.Remove(client);
            }
        }
    }
}
