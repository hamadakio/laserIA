using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LaserIA.Core.GCode;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;

namespace LaserIA.Machine.Transports;

public sealed record SdDispatchRecommendation(
    bool RecommendSd,
    int LineCount,
    double EstimatedMinutes,
    string Reason);

public sealed record Esp32SdFileEntry(string Name, string SizeText);

public sealed class Esp32SdCardClient
{
    private readonly HttpMessageHandler? _customHandler;

    public Esp32SdCardClient(HttpMessageHandler? customHandler = null)
    {
        _customHandler = customHandler;
    }

    private HttpClient CreateHttp(int timeoutSeconds = 20)
    {
        var c = _customHandler != null ? new HttpClient(_customHandler, false) : new HttpClient();
        c.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        return c;
    }

    public static SdDispatchRecommendation EvaluateJobWeight(GCodeDocument doc, MachineProfile machine)
    {
        int lines = doc.LineCount;
        double estMin = Math.Round(doc.EstimatedDuration.TotalMinutes, 1);
        int minLines = machine.SdAutoSuggestMinLines > 0 ? machine.SdAutoSuggestMinLines : 50000;
        int minMins = machine.SdAutoSuggestMinMinutes > 0 ? machine.SdAutoSuggestMinMinutes : 20;

        if (lines >= minLines || estMin >= minMins)
        {
            return new(
                true, lines, estMin,
                $"Trabalho pesado ({lines:N0} linhas / ~{estMin:0.1} min). Recomendado gravar direto pelo cartão TF (ESP32) para blindar contra quedas de USB ou hibernação do Windows.");
        }

        return new(false, lines, estMin, $"Tamanho adequado para streaming USB/Wi-Fi direto ({lines:N0} linhas / ~{estMin:0.1} min).");
    }

    public async Task<List<Esp32SdFileEntry>> ListFilesAsync(string host, int port = 80, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new InvalidOperationException("Configure o IP/host ESP32 da TTS-10 Pro primeiro.");

        using var http = CreateHttp(15);
        var url = $"http://{host.Trim()}:{Math.Clamp(port, 1, 65535)}/upload?path=/";
        using var resp = await http.GetAsync(url, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"ESP32 HTTP {(int)resp.StatusCode}: {body}");

        var list = new List<Esp32SdFileEntry>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in files.EnumerateArray())
                {
                    var name = f.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var size = f.TryGetProperty("size", out var sEl) ? sEl.ToString() : "";
                    if (!string.IsNullOrWhiteSpace(name))
                        list.Add(new Esp32SdFileEntry(name, size));
                }
            }
        }
        catch { }
        return list;
    }

    public async Task<(bool Ok, string Message)> UploadGCodeAsync(
        string host,
        int port,
        string fileName,
        string gcodeText,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            return (false, "Configure o IP/host ESP32 da TTS-10 Pro primeiro.");

        string safeName = SanitizeFileName(fileName);
        if (!safeName.EndsWith(".nc", StringComparison.OrdinalIgnoreCase) &&
            !safeName.EndsWith(".gcode", StringComparison.OrdinalIgnoreCase))
            safeName += ".nc";

        using var http = CreateHttp(90);
        var url = $"http://{host.Trim()}:{Math.Clamp(port, 1, 65535)}/upload";
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("/"), "path");
        var bytes = Encoding.UTF8.GetBytes(gcodeText);
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "myfile[]", safeName);

        using var resp = await http.PostAsync(url, form, ct);
        return resp.IsSuccessStatusCode
            ? (true, $"Arquivo '{safeName}' ({bytes.Length / 1024.0:0.1} KB) enviado ao cartão TF via Wi-Fi!")
            : (false, $"Falha ao enviar para ESP32 (HTTP {(int)resp.StatusCode}).");
    }

    public async Task<(bool Ok, string Message)> StartSdFileAsync(
        string host,
        int port,
        string fileName,
        MachineController? connectedMachine = null,
        CancellationToken ct = default)
    {
        string clean = "/" + SanitizeFileName(fileName).TrimStart('/');
        string cmd = $"[ESP220]{clean}";

        if (connectedMachine is { IsConnected: true })
        {
            await connectedMachine.SendImmediateCommandAsync(cmd, ct);
            return (true, $"Comando offline enviado: {cmd}");
        }

        if (string.IsNullOrWhiteSpace(host))
            return (false, "Máquina desconectada e IP ESP32 não configurado.");

        using var http = CreateHttp(15);
        var url = $"http://{host.Trim()}:{Math.Clamp(port, 1, 65535)}/command?commandText={Uri.EscapeDataString(cmd)}";
        using var resp = await http.GetAsync(url, ct);
        return resp.IsSuccessStatusCode
            ? (true, $"Execução autônoma iniciada no cartão TF: {clean}")
            : (false, $"ESP32 recusou execução (HTTP {(int)resp.StatusCode}).");
    }

    private static string SanitizeFileName(string raw)
    {
        var name = Path.GetFileName(string.IsNullOrWhiteSpace(raw) ? "laseria_job.nc" : raw.Trim());
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name)
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '_' or '-') sb.Append(ch);
            else sb.Append('_');
        }
        return sb.Length == 0 ? "laseria_job.nc" : sb.ToString();
    }
}
