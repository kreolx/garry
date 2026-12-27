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
    Dictionary<string, string> EquippedCosmetics,
    string[]? SpellBar = null,
    bool TutorialDone = false,
    bool HintsSeen = false);

public sealed record UpdateAccountSettingsRequestDto(
    string? Quality,
    bool? ReducedMotion,
    bool? Mute,
    bool? Muted,
    double? Volume,
    Dictionary<string, string>? EquippedCosmetics,
    string[]? SpellBar = null,
    bool? TutorialDone = null,
    bool? HintsSeen = null);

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

public sealed class AccountSettingsService(
    IAccountSettingsStore store,
    IShopCatalog catalog,
    IAccountCosmeticsNotifier? cosmeticsNotifier = null) : IAccountSettingsService
{
    public const int MaxSettingsJsonLength = 4096;
    public const int MaxEquippedCosmeticsJsonLength = 2048;
    public const int MaxEquippedSlots = 8;
    public const int SpellBarSize = 6;
    public const int MaxSpellIdLength = 64;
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
            return new AccountSettingsResultDto(false, ErrorCode.Unauthenticated, null, "Игрок не авторизован.");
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
            return new AccountSettingsResultDto(false, ErrorCode.Unauthenticated, null, "Игрок не авторизован.");
        }

        if (request.Mute.HasValue && request.Muted.HasValue && request.Mute.Value != request.Muted.Value)
        {
            return Invalid("Противоречивые значения 'mute' и 'muted'.");
        }

        var mute = request.Mute ?? request.Muted;
        if (request.Quality is null || request.ReducedMotion is null || mute is null || request.Volume is null)
        {
            return Invalid("Требуются quality, reducedMotion, mute и volume.");
        }

        var quality = request.Quality.Trim().ToLowerInvariant();
        if (quality is not ("high" or "low"))
        {
            return Invalid("Параметр quality должен быть 'high' или 'low'.");
        }

        var volume = request.Volume.Value;
        if (!double.IsFinite(volume) || volume < 0 || volume > 1)
        {
            return Invalid("Параметр volume должен быть конечным числом от 0 до 1.");
        }

        if (request.SpellBar is not null && !IsValidSpellBar(request.SpellBar))
        {
            return Invalid("Некорректная панель заклинаний.");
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
                return Invalid($"Допускается не более {MaxEquippedSlots} слотов косметики.");
            }

            foreach (var (rawSlot, rawItemId) in request.EquippedCosmetics)
            {
                var slot = rawSlot?.Trim() ?? string.Empty;
                if (!ServerShopCatalog.CosmeticSlots.Contains(slot))
                {
                    return Invalid($"Неизвестный слот косметики '{rawSlot}'.");
                }

                var itemId = rawItemId?.Trim() ?? string.Empty;
                if (itemId.Length == 0)
                {
                    continue;
                }

                if (itemId.Length > 64 || itemId.Any(char.IsControl))
                {
                    return Invalid($"Некорректный идентификатор косметики для слота '{slot}'.");
                }

                if (!catalog.TryGet(itemId, out var item))
                {
                    return new AccountSettingsResultDto(false, ErrorCode.NotFound, null, $"Косметика '{itemId}' не найдена.");
                }

                if (!ServerShopCatalog.TryGetCosmeticAppearance(item, out var itemSlot, out _) || itemSlot != slot)
                {
                    return Invalid($"Косметику '{itemId}' нельзя надеть в слот '{slot}'.");
                }

                equipped[slot] = itemId;
            }
        }

        var sanitizedSettings = JsonSerializer.Serialize(
            new StoredSettings(
                quality,
                request.ReducedMotion.Value,
                mute.Value,
                Math.Round(volume, 4),
                request.SpellBar ?? existing.SpellBar,
                // Отметки об обучении только ставятся: старый клиент не может их сбросить.
                existing.TutorialDone || request.TutorialDone == true ? true : null,
                existing.HintsSeen || request.HintsSeen == true ? true : null),
            JsonOptions);
        var sanitizedEquipped = JsonSerializer.Serialize(equipped, JsonOptions);

        if (sanitizedSettings.Length > MaxSettingsJsonLength || sanitizedEquipped.Length > MaxEquippedCosmeticsJsonLength)
        {
            return Invalid("Настройки превышают допустимый размер.");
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
                $"Косметика '{writeResult.UnownedItemId}' не принадлежит игроку.");
        }

        cosmeticsNotifier?.Notify(playerId, new Dictionary<string, string>(equipped, StringComparer.Ordinal));

        return new AccountSettingsResultDto(true, ErrorCode.Unspecified, ParseSnapshot(writeResult.Snapshot));
    }

    private static AccountSettingsDto ParseSnapshot(AccountSettingsSnapshot snapshot)
    {
        var quality = "high";
        var reducedMotion = false;
        var mute = false;
        var volume = 0.7;
        string[]? spellBar = null;
        var tutorialDone = false;
        var hintsSeen = false;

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

                if (root.TryGetProperty("spellBar", out var bar) && bar.ValueKind == JsonValueKind.Array)
                {
                    var parsedBar = bar.EnumerateArray()
                        .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : string.Empty)
                        .ToArray();
                    spellBar = IsValidSpellBar(parsedBar) ? parsedBar : null;
                }

                tutorialDone = root.TryGetProperty("tutorialDone", out var td) && td.ValueKind == JsonValueKind.True;
                hintsSeen = root.TryGetProperty("hintsSeen", out var hs) && hs.ValueKind == JsonValueKind.True;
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

        return new AccountSettingsDto(quality, reducedMotion, mute, volume, equipped, spellBar, tutorialDone, hintsSeen);
    }

    /// <summary>Идентификатор заклинания или пустая строка в каждом слоте; изучено ли оно, проверяет клиент и само применение.</summary>
    private static bool IsValidSpellBar(string?[] spellBar) =>
        spellBar.Length <= SpellBarSize
        && spellBar.All(id => id is not null
            && id.Length <= MaxSpellIdLength
            && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'));

    private static AccountSettingsResultDto Invalid(string message) =>
        new(false, ErrorCode.InvalidPayload, null, message);

    private sealed record StoredSettings(
        [property: JsonPropertyName("quality")] string Quality,
        [property: JsonPropertyName("reducedMotion")] bool ReducedMotion,
        [property: JsonPropertyName("mute")] bool Mute,
        [property: JsonPropertyName("volume")] double Volume,
        [property: JsonPropertyName("spellBar"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? SpellBar,
        [property: JsonPropertyName("tutorialDone"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TutorialDone,
        [property: JsonPropertyName("hintsSeen"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HintsSeen);
}
