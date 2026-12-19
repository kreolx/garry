using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;

namespace Hogsmeade.Server.Modules.Realtime;

public static class PlayerAppearanceResolver
{
    public const string DefaultSkinId = "default";
    public const string DefaultRobeColor = "navy";
    public const string DefaultAccessoryId = "none";
    public const string DefaultScarfColor = "ember";
    public const string DefaultHatColor = "midnight";
    public const string DefaultWandId = "wand_rowan";
    public const string DefaultModelId = "female";
    public const string DefaultBroomId = "";

    public static PlayerAppearance Resolve(IReadOnlyDictionary<string, string>? equippedCosmetics, IShopCatalog? catalog)
    {
        var appearance = new PlayerAppearance
        {
            SkinId = DefaultSkinId,
            RobeColor = DefaultRobeColor,
            AccessoryId = DefaultAccessoryId,
            ScarfColor = DefaultScarfColor,
            HatColor = DefaultHatColor,
            WandId = DefaultWandId,
            ModelId = DefaultModelId,
            BroomId = DefaultBroomId,
        };

        if (TryGetEquippedItemId(equippedCosmetics, "skin_id", out var skinId))
        {
            appearance.SkinId = skinId;
        }

        if (TryGetEquippedItemId(equippedCosmetics, "accessory_id", out var accessoryId))
        {
            appearance.AccessoryId = accessoryId;
        }

        if (TryGetEquippedItemId(equippedCosmetics, "broom_id", out var broomId))
        {
            appearance.BroomId = broomId;
        }

        if (TryResolveColor(equippedCosmetics, "robe_color", catalog, out var robeColor))
        {
            appearance.RobeColor = robeColor;
        }

        if (TryResolveColor(equippedCosmetics, "scarf_color", catalog, out var scarfColor))
        {
            appearance.ScarfColor = scarfColor;
        }

        if (TryResolveColor(equippedCosmetics, "hat_color", catalog, out var hatColor))
        {
            appearance.HatColor = hatColor;
        }

        return appearance;
    }

    private static bool TryGetEquippedItemId(
        IReadOnlyDictionary<string, string>? equippedCosmetics,
        string slot,
        out string itemId)
    {
        itemId = string.Empty;
        if (equippedCosmetics is null || !equippedCosmetics.TryGetValue(slot, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        itemId = raw.Trim();
        return itemId.Length > 0;
    }

    private static bool TryResolveColor(
        IReadOnlyDictionary<string, string>? equippedCosmetics,
        string slot,
        IShopCatalog? catalog,
        out string value)
    {
        value = string.Empty;
        if (catalog is null || !TryGetEquippedItemId(equippedCosmetics, slot, out var itemId))
        {
            return false;
        }

        try
        {
            if (!catalog.TryGet(itemId, out var item)
                || item is null
                || !ServerShopCatalog.TryGetCosmeticAppearance(item, out var itemSlot, out var rawValue)
                || !string.Equals(itemSlot, slot, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(rawValue))
            {
                return false;
            }

            value = rawValue.Trim().ToLowerInvariant();
            return value.Length > 0;
        }
        catch
        {
            // Malformed catalog metadata or custom catalog failures fall back to defaults.
            return false;
        }
    }
}
