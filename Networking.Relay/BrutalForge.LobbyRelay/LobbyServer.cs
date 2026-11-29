using System.Threading.RateLimiting;
using BrutalForge.LobbyRelay.Wire;
using Microsoft.AspNetCore.RateLimiting;

namespace BrutalForge.LobbyRelay;

public static class LobbyServer
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<LobbyRegistry>();
        builder.Services.AddSingleton<RelayWorker>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RelayWorker>());
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext,string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit=120, Window=TimeSpan.FromMinutes(1), QueueLimit=0 }));
        });
        var app = builder.Build();
        app.UseRateLimiter();
        app.MapGet("/health", () => Results.Ok(new { status="ready" }));
        app.MapPost("/v1/rooms", (LobbyRegistry rooms, RelayWorker relay) =>
        {
            var room = rooms.Create();
            return room == null ? Results.StatusCode(503) : Results.Ok(new RoomTicket(room.Value.Code, room.Value.Token, relay.Port));
        });
        app.MapPost("/v1/rooms/{code}/join", (string code, LobbyRegistry rooms, RelayWorker relay) =>
        {
            var result = rooms.Join(RelayProtocol.NormalizeCode(code));
            return result.Token != Guid.Empty ? Results.Ok(new RoomTicket(result.Code, result.Token, relay.Port))
                : result.Full ? Results.Conflict() : Results.NotFound();
        });
        app.MapDelete("/v1/session", (HttpContext context, LobbyRegistry rooms) =>
        {
            var auth = context.Request.Headers.Authorization.ToString();
            if (!auth.StartsWith("Bearer ", StringComparison.Ordinal) || !Guid.TryParseExact(auth[7..], "N", out var token))
                return Results.Unauthorized();
            rooms.Remove(token); return Results.NoContent();
        });
        return app;
    }
}
