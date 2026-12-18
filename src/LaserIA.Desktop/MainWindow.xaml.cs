using System.ComponentModel;
using System.IO;
using System.Windows;
using LaserIA.Camera;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;

namespace LaserIA.Desktop;

public partial class MainWindow : Window
{
    private WebApplication? _webApp;
    private Task? _serverTask;
    private bool _isClosingCleanly;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoadedAsync;
        Closing += OnClosingAsync;
    }

    private async void OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            _webApp = LaserIaHostBuilder.BuildServer();
            var settings = _webApp.Services.GetRequiredService<AppSettings>();
            _serverTask = _webApp.RunAsync();

            var localIp = CameraStateService.GetLocalIpv4();
            Title = $"LaserIA — Estúdio Laser AI-First  |  Wi-Fi: http://{localIp}:{settings.ServerPort}";

            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LaserIA",
                "WebView2");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.PermissionRequested += (_, args) =>
            {
                if (args.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera)
                {
                    args.State = CoreWebView2PermissionState.Allow;
                }
            };

            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            try
            {
                await WebView.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
            }
            catch
            {
            }
            WebView.CoreWebView2.Navigate($"http://127.0.0.1:{settings.ServerPort}/?v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Erro ao iniciar o LaserIA:\n{ex.Message}",
                "LaserIA",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void OnClosingAsync(object? sender, CancelEventArgs e)
    {
        if (_isClosingCleanly || _webApp == null) return;

        e.Cancel = true;
        _isClosingCleanly = true;

        try
        {
            var mc = _webApp.Services.GetRequiredService<MachineController>();
            await mc.EmergencySafeShutdownAsync();
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _webApp.StopAsync(stopCts.Token);
            if (_serverTask != null)
                await _serverTask.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }
        finally
        {
            Close();
        }
    }
}
