using System.Net;
using System.Net.Sockets;
using LaserIA.AI.Agent;
using LaserIA.AI.Gemini;
using LaserIA.AI.Workspace;
using LaserIA.Camera;
using LaserIA.Core.Materials;
using LaserIA.Core.Settings;
using LaserIA.Machine.Controller;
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
        builder.Services.AddSingleton<MachineController>();
        builder.Services.AddSingleton<CameraStateService>();
        builder.Services.AddSingleton<WorkspaceStateService>();
        builder.Services.AddSingleton<IWorkspaceContext>(sp => sp.GetRequiredService<WorkspaceStateService>());
        builder.Services.AddSingleton<IGeminiClient, GeminiClient>();
        builder.Services.AddSingleton<SafetyGate>();
        builder.Services.AddSingleton<LaserAiAgent>();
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
        hub.AttachEvents(
            app.Services.GetRequiredService<MachineController>(),
            app.Services.GetRequiredService<WorkspaceStateService>(),
            app.Services.GetRequiredService<CameraStateService>());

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
