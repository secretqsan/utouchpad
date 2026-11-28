using System.Net.Http.Headers;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Serilog;
using Serilog.Events;
using Utochpad.Service;
using Utochpad.Service.Protocol;

var paths = new DataPaths();

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Warning()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        paths.ServiceLogPath,
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 3,
        shared: true)
    .CreateLogger();

try
{
    var config = ServiceConfig.Load(paths.DataDirectory);

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
    });

    builder.Host.UseWindowsService(options => options.ServiceName = UtochpadConstants.ServiceName);
    builder.Logging.ClearProviders();
    builder.Host.UseSerilog();

    builder.Services.AddSingleton(paths);
    builder.Services.AddSingleton(config);
    builder.Services.AddSingleton<ViiperManager>();
    builder.Services.AddSingleton<PhoneHub>();
    builder.Services.AddHostedService<CpPipeServer>();
    builder.Services.AddHostedService<UiPipeServer>();

    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.ListenAnyIP(config.Port, listen =>
        {
            // Self-signed certificate; the phone pins its SHA-256 from the QR
            // code, so no CA chain is involved. HTTP/1.1 keeps the WebSocket
            // setup on the most widely supported path.
            listen.Protocols = HttpProtocols.Http1;
            listen.UseHttps(config.GetServerCertificate());
        });
        kestrel.AddServerHeader = false;
    });

    var app = builder.Build();

    app.UseWebSockets(new WebSocketOptions
    {
        KeepAliveInterval = TimeSpan.FromSeconds(20),
    });

    app.MapPost("/pair", async (
        PairRequest? request,
        PhoneHub hub,
        CancellationToken cancellationToken) =>
    {
        if (request is null)
            return Results.Json(
                new ApiError("请求格式无效"),
                JsonDefaults.Options,
                statusCode: StatusCodes.Status400BadRequest);

        var (status, response, error) = await hub.PairAsync(request, cancellationToken);

        return status == StatusCodes.Status200OK
            ? Results.Json(response!, JsonDefaults.Options)
            : Results.Json(
                new ApiError(error ?? "配对失败"),
                JsonDefaults.Options,
                statusCode: status);
    });

    app.Map("/ws", async context =>
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var hub = context.RequestServices.GetRequiredService<PhoneHub>();
        if (!hub.IsAuthorized(GetBearerToken(context.Request)))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(
                new ApiError("配对信息已失效，请重新配对。"), JsonDefaults.Options);
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        await hub.HandleWebSocketAsync(socket, context.RequestAborted);
    });

    var viiper = app.Services.GetRequiredService<ViiperManager>();
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        _ = Task.Run(() => viiper.StartAsync());
    });

    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Utochpad service terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static string? GetBearerToken(HttpRequest request) =>
    AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header) &&
    string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
        ? header.Parameter
        : null;
