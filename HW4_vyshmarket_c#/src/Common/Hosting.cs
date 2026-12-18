using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace VyshMarket.Common;

public static class Hosting
{
    public static void RegisterWorker<T>(this WebApplicationBuilder builder, Database store,
        string outbound, string inbound, string group, Action<T> process) where T : IOrderEvent
    {
        var broker = builder.Configuration["BROKER"] ?? "localhost:6379";
        builder.Services.AddHostedService(sp => new MessageWorker<T>(store, broker, outbound,
            inbound, group, process, sp.GetRequiredService<ILogger<MessageWorker<T>>>()));
    }

    public static void UseMarketApi(this WebApplication app, Database db)
    {
        app.Use(async (context, next) =>
        {
            try { await next(); }
            catch (ApiError error)
            {
                await Results.Problem(statusCode: error.Status, detail: error.Message)
                    .ExecuteAsync(context);
            }
        });
        app.MapGet("/health", () =>
        {
            db.Read(session => session.Query("SELECT seq FROM outbox LIMIT 1", row => row.GetInt64(0)));
            return Results.Ok(new { status = "ok" });
        });
    }

    public static string UserId(this HttpContext context)
    {
        var header = context.Request.Headers["X-User-Id"];
        if (header.Count != 1 || string.IsNullOrWhiteSpace(header[0]) || header[0]!.Length > 128)
            throw new ApiError(400, "Supply one X-User-Id header (1–128 characters).");
        return header[0]!.Trim();
    }
}
