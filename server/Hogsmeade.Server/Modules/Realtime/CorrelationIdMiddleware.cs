using System.Diagnostics;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";
    public const string ItemKey = "Hogsmeade.CorrelationId";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context);
        context.Items[ItemKey] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId,
            ["RequestPath"] = context.Request.Path.Value,
        });
        Activity.Current?.SetBaggage("correlation_id", correlationId);
        await next(context).ConfigureAwait(false);
    }

    private static string ResolveCorrelationId(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue(HeaderName, out var values))
        {
            var candidate = values.ToString().Trim();
            if (candidate.Length is >= 1 and <= 64 && candidate.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
            {
                return candidate;
            }
        }

        return Guid.NewGuid().ToString("N");
    }
}
