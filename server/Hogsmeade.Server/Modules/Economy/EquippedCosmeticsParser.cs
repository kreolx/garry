using System.Text.Json;

namespace Hogsmeade.Server.Modules.Economy;

public static class EquippedCosmeticsParser
{
    public static IReadOnlyList<string> ParseEquippedItemIds(string? equippedCosmeticsJson)
    {
        if (string.IsNullOrWhiteSpace(equippedCosmeticsJson))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(equippedCosmeticsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var itemIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!ServerShopCatalog.CosmeticSlots.Contains(property.Name)
                    || property.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var itemId = property.Value.GetString()?.Trim();
                if (string.IsNullOrEmpty(itemId)
                    || itemId.Length > 64
                    || itemId.Any(char.IsControl))
                {
                    continue;
                }

                itemIds.Add(itemId);
            }

            return itemIds.ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
