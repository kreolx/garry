using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Realtime;

public static class BotHostPresenceEndpoint
{
    public static async Task HandleAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<BotHostPresenceOptions>>().Value;
        if (string.IsNullOrWhiteSpace(options.ControlKey))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!TryGetAuthorizationHeader(context.Request, out var authorization)
            || !BotHostPresenceCounter.IsAuthorized(options.ControlKey, authorization))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!context.Request.HasJsonContentType())
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var body = await ReadBoundedBodyAsync(context.Request, context.RequestAborted).ConfigureAwait(false);
        if (body is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        HashSet<string> botPlayerIds;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!BotHostPresenceCounter.TryParseBotPlayerIds(document.RootElement, out botPlayerIds))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
        }
        catch (JsonException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var simulation = context.RequestServices.GetRequiredService<SimulationBackgroundService>();
        var count = simulation.CountActivePlayers(botPlayerIds);
        context.Response.StatusCode = StatusCodes.Status200OK;
        await context.Response.WriteAsJsonAsync(
            new
            {
                activePlayers = count.ActivePlayers,
                syntheticPlayers = count.SyntheticPlayers,
                humanPlayers = count.HumanPlayers,
            },
            context.RequestAborted).ConfigureAwait(false);
    }

    private static bool TryGetAuthorizationHeader(HttpRequest request, out string? authorization)
    {
        authorization = null;
        if (!request.Headers.TryGetValue("Authorization", out var values) || values.Count != 1)
        {
            return false;
        }

        authorization = values[0];
        return !string.IsNullOrEmpty(authorization);
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength is > BotHostPresenceCounter.MaxRequestBytes)
        {
            return null;
        }

        if (request.ContentLength is 0)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > BotHostPresenceCounter.MaxRequestBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.Length == 0 ? null : buffer.ToArray();
    }
}
