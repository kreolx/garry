namespace Hogsmeade.Server.Modules.Payments;

public interface IPaymentCatalog
{
    IReadOnlyList<PaymentPackageDto> Packages { get; }
    bool TryGet(string? packageId, out PaymentPackageDto package);
    string? FindPackageId(long galleonsAmount, long amountMinorUnits, string currency);
}

public sealed class ServerPaymentCatalog : IPaymentCatalog
{
    private static readonly IReadOnlyList<PaymentPackageDto> PackageList =
    [
        new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB", 14),
        new PaymentPackageDto("galleons_300", "300 Galleons", "A purse of 300 galleons.", 300, 24_900, "RUB", 35),
        new PaymentPackageDto("galleons_700", "700 Galleons", "A chest of 700 galleons.", 700, 49_900, "RUB", 71),
        new PaymentPackageDto("galleons_1500", "1500 Galleons", "A vault of 1500 galleons.", 1500, 89_900, "RUB", 128),
    ];

    private static readonly Dictionary<string, PaymentPackageDto> ById =
        PackageList.ToDictionary(x => x.PackageId, StringComparer.Ordinal);

    public IReadOnlyList<PaymentPackageDto> Packages => PackageList;

    public bool TryGet(string? packageId, out PaymentPackageDto package)
    {
        if (!string.IsNullOrEmpty(packageId) && ById.TryGetValue(packageId, out var found))
        {
            package = found;
            return true;
        }

        package = null!;
        return false;
    }

    public string? FindPackageId(long galleonsAmount, long amountMinorUnits, string currency) =>
        PackageList.FirstOrDefault(x =>
            x.GalleonsAmount == galleonsAmount
            && x.AmountMinorUnits == amountMinorUnits
            && string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase))?.PackageId;
}
