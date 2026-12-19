using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class BotHostPresenceOptions
{
    public const string SectionName = "BotHost";

    public string ControlKey { get; set; } = string.Empty;
}

public readonly record struct BotHostPresenceCount(int ActivePlayers, int SyntheticPlayers, int HumanPlayers);

public static class BotHostPresenceCounter
{
    public const int MaxBotPlayerIds = 512;
    public const int MaxPlayerIdLength = 128;
    public const int MaxRequestBytes = 96 * 1024;

    public static BotHostPresenceCount Count(
        IEnumerable<string> activePlayerIds,
        IReadOnlySet<string> syntheticBotPlayerIds)
    {
        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var playerId in activePlayerIds)
        {
            if (!string.IsNullOrEmpty(playerId))
            {
                activeIds.Add(playerId);
            }
        }

        var synthetic = 0;
        foreach (var activeId in activeIds)
        {
            if (syntheticBotPlayerIds.Contains(activeId))
            {
                synthetic++;
            }
        }

        return new BotHostPresenceCount(activeIds.Count, synthetic, activeIds.Count - synthetic);
    }

    public static bool TryParseBotPlayerIds(JsonElement root, out HashSet<string> botPlayerIds)
    {
        botPlayerIds = new HashSet<string>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("botPlayerIds", out var idsElement)
            || idsElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        if (idsElement.GetArrayLength() > MaxBotPlayerIds)
        {
            return false;
        }

        foreach (var element in idsElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var id = element.GetString();
            if (!IsValidPlayerId(id))
            {
                return false;
            }

            botPlayerIds.Add(id!);
        }

        return true;
    }

    public static bool IsValidPlayerId(string? playerId)
    {
        if (string.IsNullOrEmpty(playerId)
            || playerId.Length > MaxPlayerIdLength
            || string.IsNullOrWhiteSpace(playerId)
            || playerId.Trim().Length != playerId.Length)
        {
            return false;
        }

        for (var i = 0; i < playerId.Length; i++)
        {
            if (char.IsControl(playerId[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsAuthorized(string configuredKey, string? authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(configuredKey) || string.IsNullOrEmpty(authorizationHeader))
        {
            return false;
        }

        const string bearerPrefix = "Bearer ";
        if (!authorizationHeader.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var providedKey = authorizationHeader[bearerPrefix.Length..];
        if (providedKey.Length == 0)
        {
            return false;
        }

        // Compare fixed-length digests so the check is constant-time regardless of key length.
        Span<byte> expectedDigest = stackalloc byte[32];
        Span<byte> providedDigest = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey), expectedDigest);
        SHA256.HashData(Encoding.UTF8.GetBytes(providedKey), providedDigest);
        return CryptographicOperations.FixedTimeEquals(expectedDigest, providedDigest);
    }
}
