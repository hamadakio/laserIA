using System.Net;
using System.Net.Sockets;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.AI.Workspace;
using LaserIA.Cam.Vector;
using LaserIA.Camera;
using LaserIA.Core.Jobs;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
using LaserIA.Machine.Transports;
using LaserIA.Server.Endpoints;
using LaserIA.Server.Services;
using Microsoft.Extensions.FileProviders;

namespace LaserIA.Server;

public static class LaserIaHostBuilder
{
    public static WebApplication BuildServer(string[]? args = null, int? preferredPort = null, string? customWwwRoot = null)
    {
        var settings = AppSettings.Load();
        int port = preferredPort ?? settings.ServerPort;
        if (!IsPortAvailable(port))
            port = FindFreePort(port + 1);
        settings.ServerPort = port;

        var builder = WebApplication.CreateBuilder(args ?? Array.Empty<string>());
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        builder.Logging.ClearProviders();

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<MaterialLibraryService>();
        builder.Services.AddSingleton<JigLibraryService>();
        builder.Services.AddSingleton<JobHistoryService>();
        builder.Services.AddSingleton<JobRecoveryService>();
        builder.Services.AddSingleton<LaserHourMeterService>();
        builder.Services.AddSingleton<LensHealthHistoryService>();
        builder.Services.AddSingleton<RotaryProfileService>();
        builder.Services.AddSingleton<Esp32SdCardClient>();
        builder.Services.AddSingleton<MachineController>();
        builder.Services.AddSingleton<CameraStateService>();
        builder.Services.AddSingleton<VisualSafetySentinel>();
        builder.Services.AddSingleton<WorkspaceStateService>();
        builder.Services.AddSingleton<IWorkspaceContext>(sp => sp.GetRequiredService<WorkspaceStateService>());
        builder.Services.AddSingleton<IGeminiClient, UnifiedAiClient>();
        builder.Services.AddSingleton<VisionAutoCalibrator>();
        builder.Services.AddSingleton<MaterialScientistService>();
        builder.Services.AddSingleton<MachineVisualDoctor>();
        builder.Services.AddSingleton<PhotoStudioAutoCurator>();
        builder.Services.AddSingleton<OrderToBatchParser>();
        builder.Services.AddSingleton<SafetyGate>();
        builder.Services.AddSingleton<LaserAiAgent>();
        builder.Services.AddSingleton<NotificationService>();
        builder.Services.AddSingleton<JobLifecycleTracker>();
        builder.Services.AddSingleton<WebSocketHub>();

        builder.Services.ConfigureHttpJsonOptions(opts =>
        {
            opts.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        });

        var app = builder.Build();

        var wwwRoot = customWwwRoot ?? ResolveWwwRoot();
        var fileProvider = new PhysicalFileProvider(wwwRoot);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = fileProvider,
            OnPrepareResponse = ctx =>
            {
                ctx.Context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                ctx.Context.Response.Headers["Pragma"] = "no-cache";
                ctx.Context.Response.Headers["Expires"] = "0";
            }
        });

        app.UseWebSockets();

        var hub = app.Services.GetRequiredService<WebSocketHub>();
        var machine = app.Services.GetRequiredService<MachineController>();
        var workspace = app.Services.GetRequiredService<WorkspaceStateService>();
        hub.AttachEvents(
            machine,
            workspace,
            app.Services.GetRequiredService<CameraStateService>());
        var notif = app.Services.GetRequiredService<NotificationService>();
        notif.AttachEvents(machine);
        app.Services.GetRequiredService<JobLifecycleTracker>().Attach(machine, workspace);

        var camService = app.Services.GetRequiredService<CameraStateService>();
        var sentinel = app.Services.GetRequiredService<VisualSafetySentinel>();
        hub.AttachSentinel(sentinel);
        sentinel.AnomalyTriggered += ev =>
            _ = notif.SendCriticalAlertAsync($"LaserIA — ALERTA CRÍTICO ({ev.Kind})", $"{ev.Summary} | Ação: {ev.ActionTaken}");
        sentinel.StartLoop(
            () => machine.IsJobRunning,
            () => camService.GetBestBedViewJpeg(),
            async action =>
            {
                if (action == SentinelAction.EmergencyStop)
                    await machine.EmergencyStopAsync();
                else if (action == SentinelAction.Pause)
                    await machine.PauseJobAsync();
            });

        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path == "/ws")
            {
                if (!ctx.WebSockets.IsWebSocketRequest)
                {
                    ctx.Response.StatusCode = 400;
                    return;
                }
                using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
                await hub.HandleConnectionAsync(ws, ctx.RequestAborted);
                return;
            }
            await next();
        });

        app.MapLaserIaApis();
        return app;
    }

    private static string ResolveWwwRoot()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "LaserIA.Server", "wwwroot")
        };
        foreach (var c in candidates)
        {
            if (Directory.Exists(c)) return c;
        }
        var fallback = candidates[0];
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static bool IsPortAvailable(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int FindFreePort(int start)
    {
        for (int p = start; p < start + 100; p++)
        {
            if (IsPortAvailable(p)) return p;
        }
        return 5099;
    }
}
