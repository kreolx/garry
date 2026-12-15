using System.Text.Json;
using System.Text.Json.Serialization;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Server.Modules.Economy;

public sealed record AccountSettingsDto(
    string Quality,
    bool ReducedMotion,
    bool Mute,
    double Volume,
    Dictionary<string, string> EquippedCosmetics);

public sealed record UpdateAccountSettingsRequestDto(
    string? Quality,
    bool? ReducedMotion,
    bool? Mute,
    bool? Muted,
    double? Volume,
    Dictionary<string, string>? EquippedCosmetics);

public sealed record AccountSettingsResultDto(
    bool Success,
    ErrorCode ErrorCode,
    AccountSettingsDto? Settings,
    string? Message = null);

public interface IAccountSettingsService
{
    Task<AccountSettingsResultDto> GetAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<AccountSettingsResultDto> UpdateAsync(Guid playerId, UpdateAccountSettingsRequestDto request, CancellationToken cancellationToken = default);
}

public sealed class AccountSettingsService(IAccountSettingsStore store, IShopCatalog catalog) : IAccountSettingsService
{
    public const int MaxSettingsJsonLength = 4096;
    public const int MaxEquippedCosmeticsJsonLength = 2048;
    public const int MaxEquippedSlots = 8;
    public const int MaxRequestBodyBytes = 16_384;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public async Task<AccountSettingsResultDto> GetAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new AccountSettingsResultDto(false, ErrorCode.Unauthenticated, null, "Player is not authenticated.");
        }

        var snapshot = await store.GetAsync(playerId, cancellationToken);
        return new AccountSettingsResultDto(true, ErrorCode.Unspecified, ParseSnapshot(snapshot));
    }

    public async Task<AccountSettingsResultDto> UpdateAsync(
        Guid playerId,
        UpdateAccountSettingsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new AccountSettingsResultDto(false, ErrorCode.Unauthenticated, null, "Player is not authenticated.");
        }

        if (request.Mute.HasValue && request.Muted.HasValue && request.Mute.Value != request.Muted.Value)
        {
            return Invalid("Conflicting 'mute' and 'muted' values.");
        }

        var mute = request.Mute ?? request.Muted;
        if (request.Quality is null || request.ReducedMotion is null || mute is null || request.Volume is null)
        {
            return Invalid("quality, reducedMotion, mute and volume are required.");
        }

        var quality = request.Quality.Trim().ToLowerInvariant();
        if (quality is not ("high" or "low"))
        {
            return Invalid("quality must be 'high' or 'low'.");
        }

        var volume = request.Volume.Value;
        if (!double.IsFinite(volume) || volume < 0 || volume > 1)
        {
            return Invalid("volume must be a finite number between 0 and 1.");
        }

        var existing = ParseSnapshot(await store.GetAsync(playerId, cancellationToken));
        var equipped = new SortedDictionary<string, string>(StringComparer.Ordinal);

        if (request.EquippedCosmetics is null)
        {
            foreach (var (slot, itemId) in existing.EquippedCosmetics)
            {
                equipped[slot] = itemId;
            }
        }
        else
        {
            if (request.EquippedCosmetics.Count > MaxEquippedSlots)
            {
                return Invalid($"At most {MaxEquippedSlots} equipped cosmetic slots are allowed.");
            }

            foreach (var (rawSlot, rawItemId) in request.EquippedCosmetics)
            {
                var slot = rawSlot?.Trim() ?? string.Empty;
                if (!ServerShopCatalog.CosmeticSlots.Contains(slot))
                {
                    return Invalid($"Unknown cosmetic slot '{rawSlot}'.");
                }

                var itemId = rawItemId?.Trim() ?? string.Empty;
                if (itemId.Length == 0)
                {
                    continue;
                }

                if (itemId.Length > 64 || itemId.Any(char.IsControl))
                {
                    return Invalid($"Invalid cosmetic item id for slot '{slot}'.");
                }

                if (!catalog.TryGet(itemId, out var item))
                {
                    return new AccountSettingsResultDto(false, ErrorCode.NotFound, null, $"Unknown cosmetic item '{itemId}'.");
                }

                if (!ServerShopCatalog.TryGetCosmeticAppearance(item, out var itemSlot, out _) || itemSlot != slot)
                {
                    return Invalid($"Cosmetic '{itemId}' cannot be equipped in slot '{slot}'.");
                }

                equipped[slot] = itemId;
            }
        }

        var sanitizedSettings = JsonSerializer.Serialize(
            new StoredSettings(quality, request.ReducedMotion.Value, mute.Value, Math.Round(volume, 4)),
            JsonOptions);
        var sanitizedEquipped = JsonSerializer.Serialize(equipped, JsonOptions);

        if (sanitizedSettings.Length > MaxSettingsJsonLength || sanitizedEquipped.Length > MaxEquippedCosmeticsJsonLength)
        {
            return Invalid("Settings payload exceeds size limits.");
        }

        var writeResult = await store.UpdateAsync(
            playerId,
            sanitizedSettings,
            sanitizedEquipped,
            equipped.Values.Distinct(StringComparer.Ordinal).ToArray(),
            cancellationToken);

        if (!writeResult.Success || writeResult.Snapshot is null)
        {
            return new AccountSettingsResultDto(
                false,
                ErrorCode.PermissionDenied,
                null,
                $"Cosmetic '{writeResult.UnownedItemId}' is not owned by the player.");
        }

        return new AccountSettingsResultDto(true, ErrorCode.Unspecified, ParseSnapshot(writeResult.Snapshot));
    }

    private static AccountSettingsDto ParseSnapshot(AccountSettingsSnapshot snapshot)
    {
        var quality = "high";
        var reducedMotion = false;
        var mute = false;
        var volume = 0.7;

        try
        {
            using var doc = JsonDocument.Parse(snapshot.SettingsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("quality", out var q) && q.ValueKind == JsonValueKind.String)
                {
                    var parsed = q.GetString()?.Trim().ToLowerInvariant();
                    if (parsed is "high" or "low")
                    {
                        quality = parsed;
                    }
                }

                if (root.TryGetProperty("reducedMotion", out var rm) && (rm.ValueKind is JsonValueKind.True or JsonValueKind.False))
                {
                    reducedMotion = rm.GetBoolean();
                }

                if (root.TryGetProperty("mute", out var m) && (m.ValueKind is JsonValueKind.True or JsonValueKind.False))
                {
                    mute = m.GetBoolean();
                }

                if (root.TryGetProperty("volume", out var v) && v.ValueKind == JsonValueKind.Number
                    && v.TryGetDouble(out var parsedVolume) && double.IsFinite(parsedVolume) && parsedVolume is >= 0 and <= 1)
                {
                    volume = Math.Round(parsedVolume, 4);
                }
            }
        }
        catch (JsonException)
        {
        }

        var equipped = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(snapshot.EquippedCosmeticsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (equipped.Count >= MaxEquippedSlots
                        || !ServerShopCatalog.CosmeticSlots.Contains(prop.Name)
                        || prop.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var itemId = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(itemId) && itemId.Length <= 64)
                    {
                        equipped[prop.Name] = itemId;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return new AccountSettingsDto(quality, reducedMotion, mute, volume, equipped);
    }

    private static AccountSettingsResultDto Invalid(string message) =>
        new(false, ErrorCode.InvalidPayload, null, message);

    private sealed record StoredSettings(
        [property: JsonPropertyName("quality")] string Quality,
        [property: JsonPropertyName("reducedMotion")] bool ReducedMotion,
        [property: JsonPropertyName("mute")] bool Mute,
        [property: JsonPropertyName("volume")] double Volume);
}
