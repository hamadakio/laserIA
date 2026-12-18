using LaserIA.Camera;
using LaserIA.Core.Settings;
using LaserIA.Server;

var app = LaserIaHostBuilder.BuildServer(args);
var settings = app.Services.GetRequiredService<AppSettings>();
var localIp = CameraStateService.GetLocalIpv4();

Console.WriteLine("==============================================");
Console.WriteLine("  LaserIA Server (AI-First Laser Studio)");
Console.WriteLine($"  Local:  http://127.0.0.1:{settings.ServerPort}");
Console.WriteLine($"  Wi-Fi:  http://{localIp}:{settings.ServerPort}");
Console.WriteLine($"  Camera: http://{localIp}:{settings.ServerPort}/camera.html");
Console.WriteLine("==============================================");

await app.RunAsync();
