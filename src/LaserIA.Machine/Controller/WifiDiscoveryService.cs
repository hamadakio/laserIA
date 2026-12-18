using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LaserIA.Machine.Controller;

public sealed record DiscoveredWifiDevice(string IpAddress, int Port, string Protocol);

public static class WifiDiscoveryService
{
    public static async Task<List<DiscoveredWifiDevice>> ScanLocalNetworkAsync(CancellationToken ct = default)
    {
        var subnetPrefixes = GetLocalIpv4Prefixes();
        var ports = new[] { (Port: 23, Proto: "Telnet"), (Port: 81, Proto: "ESP8266-WS") };
        var found = new List<DiscoveredWifiDevice>();
        var gate = new object();

        var tasks = new List<Task>();
        using var sem = new SemaphoreSlim(48);

        foreach (var prefix in subnetPrefixes)
        {
            for (int host = 1; host <= 254; host++)
            {
                var ip = $"{prefix}.{host}";
                foreach (var target in ports)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        await sem.WaitAsync(ct);
                        try
                        {
                            using var tcp = new TcpClient();
                            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            timeoutCts.CancelAfter(220);
                            await tcp.ConnectAsync(IPAddress.Parse(ip), target.Port, timeoutCts.Token);
                            lock (gate)
                                found.Add(new DiscoveredWifiDevice(ip, target.Port, target.Proto));
                        }
                        catch { }
                        finally
                        {
                            sem.Release();
                        }
                    }, ct));
                }
            }
        }

        await Task.WhenAll(tasks);
        return found.OrderBy(d => d.IpAddress).ThenBy(d => d.Port).ToList();
    }

    private static List<string> GetLocalIpv4Prefixes()
    {
        var prefixes = new HashSet<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var bytes = ua.Address.GetAddressBytes();
                        prefixes.Add($"{bytes[0]}.{bytes[1]}.{bytes[2]}");
                    }
                }
            }
        }
        catch { }
        return prefixes.ToList();
    }
}
