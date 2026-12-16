using System.Globalization;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;

namespace Hogsmeade.Server.Persistence.Stores;

internal static class LedgerReceipt
{
    public const int MaxLength = 128;

    public static string EncodePurchase(
        string itemId,
        uint quantity,
        long galleons,
        long tickets,
        long version,
        ErrorCode errorCode) =>
        Guard(string.Join('|',
            "p",
            itemId,
            quantity.ToString(CultureInfo.InvariantCulture),
            galleons.ToString(CultureInfo.InvariantCulture),
            tickets.ToString(CultureInfo.InvariantCulture),
            version.ToString(CultureInfo.InvariantCulture),
            ((int)errorCode).ToString(CultureInfo.InvariantCulture)));

    public static bool TryDecodePurchase(string? value, out PurchaseReceipt receipt)
    {
        receipt = default!;
        var parts = Split(value, 7);
        if (parts is null || parts[0] != "p"
            || !uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
            || !long.TryParse(parts[3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var galleons)
            || !long.TryParse(parts[4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tickets)
            || !long.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            || !int.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out var errorCode))
        {
            return false;
        }

        receipt = new PurchaseReceipt(parts[1], quantity, galleons, tickets, version, (ErrorCode)errorCode);
        return true;
    }

    public static string EncodeConsume(
        string itemId,
        uint quantity,
        int remaining,
        long galleons,
        long tickets,
        long version,
        double? manaCurrent = null,
        double? manaMax = null,
        double? manaRestored = null) =>
        Guard(string.Join('|',
            "c",
            itemId,
            quantity.ToString(CultureInfo.InvariantCulture),
            remaining.ToString(CultureInfo.InvariantCulture),
            galleons.ToString(CultureInfo.InvariantCulture),
            tickets.ToString(CultureInfo.InvariantCulture),
            version.ToString(CultureInfo.InvariantCulture),
            ((int)ErrorCode.Unspecified).ToString(CultureInfo.InvariantCulture),
            manaCurrent?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
            manaMax?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
            manaRestored?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty));

    public static bool TryDecodeConsume(string? value, out ConsumeReceipt receipt)
    {
        receipt = default!;
        var parts = Split(value, 8);
        if (parts is not null)
        {
            if (parts[0] != "c"
                || !uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
                || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var remaining)
                || !long.TryParse(parts[4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var galleons)
                || !long.TryParse(parts[5], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tickets)
                || !long.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            {
                return false;
            }

            receipt = new ConsumeReceipt(parts[1], quantity, remaining, galleons, tickets, version);
            return true;
        }

        parts = Split(value, 11);
        if (parts is null || parts[0] != "c"
            || !uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var manaQuantity)
            || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var manaRemaining)
            || !long.TryParse(parts[4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var manaGalleons)
            || !long.TryParse(parts[5], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var manaTickets)
            || !long.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out var manaVersion)
            || !TryParseOptionalDouble(parts[8], out var manaCurrent)
            || !TryParseOptionalDouble(parts[9], out var manaMax)
            || !TryParseOptionalDouble(parts[10], out var manaRestored))
        {
            return false;
        }

        receipt = new ConsumeReceipt(parts[1], manaQuantity, manaRemaining, manaGalleons, manaTickets, manaVersion, manaCurrent, manaMax, manaRestored);
        return true;
    }

    public static string EncodeTickets(
        long galleons,
        long tickets,
        long version,
        string? callerReferenceId) =>
        Guard(string.Join('|',
            "t",
            galleons.ToString(CultureInfo.InvariantCulture),
            tickets.ToString(CultureInfo.InvariantCulture),
            version.ToString(CultureInfo.InvariantCulture),
            callerReferenceId ?? string.Empty));

    public static bool TryDecodeTickets(string? value, out TicketsReceipt receipt)
    {
        receipt = default!;
        var parts = Split(value, 5);
        if (parts is null || parts[0] != "t"
            || !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var galleons)
            || !long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tickets)
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            return false;
        }

        receipt = new TicketsReceipt(galleons, tickets, version, parts[4]);
        return true;
    }

    public static string EncodeSpend(
        long galleons,
        long tickets,
        long version,
        string? callerReferenceId) =>
        Guard(string.Join('|',
            "s",
            galleons.ToString(CultureInfo.InvariantCulture),
            tickets.ToString(CultureInfo.InvariantCulture),
            version.ToString(CultureInfo.InvariantCulture),
            callerReferenceId ?? string.Empty));

    public static bool TryDecodeSpend(string? value, out SpendReceipt receipt)
    {
        receipt = default!;
        var parts = Split(value, 5);
        if (parts is null || parts[0] != "s"
            || !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var galleons)
            || !long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tickets)
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            return false;
        }

        receipt = new SpendReceipt(galleons, tickets, version, parts[4]);
        return true;
    }

    public static string EncodeGrant(
        long galleons,
        long tickets,
        long version) =>
        Guard(string.Join('|',
            "g",
            galleons.ToString(CultureInfo.InvariantCulture),
            tickets.ToString(CultureInfo.InvariantCulture),
            version.ToString(CultureInfo.InvariantCulture)));

    public static bool TryDecodeGrant(string? value, out GrantReceipt receipt)
    {
        receipt = default!;
        var parts = Split(value, 4);
        if (parts is null || parts[0] != "g"
            || !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var galleons)
            || !long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tickets)
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            return false;
        }

        receipt = new GrantReceipt(galleons, tickets, version);
        return true;
    }

    public static string EncodePayment(
        Guid orderId,
        long galleons,
        long tickets,
        long version) =>
        Guard(string.Join('|',
            "pay",
            orderId.ToString("D"),
            galleons.ToString(CultureInfo.InvariantCulture),
            tickets.ToString(CultureInfo.InvariantCulture),
            version.ToString(CultureInfo.InvariantCulture)));

    public static bool TryDecodePayment(string? value, out PaymentReceipt receipt)
    {
        receipt = default!;
        var parts = Split(value, 5);
        if (parts is null || parts[0] != "pay"
            || !Guid.TryParseExact(parts[1], "D", out var orderId)
            || !long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var galleons)
            || !long.TryParse(parts[3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tickets)
            || !long.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            return false;
        }

        receipt = new PaymentReceipt(orderId, galleons, tickets, version);
        return true;
    }

    public static string? ExtractDisplayReference(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var parts = value.Split('|');
        if (parts.Length == 5 && parts[0] == "t")
        {
            return string.IsNullOrEmpty(parts[4]) ? null : parts[4];
        }

        if (parts.Length == 5 && parts[0] == "pay")
        {
            return parts[1];
        }

        if (parts.Length == 5 && parts[0] == "p" || parts.Length == 8 && parts[0] == "c" || parts.Length == 11 && parts[0] == "c")
        {
            return parts[1];
        }

        return value.Length <= 64 ? value : null;
    }

    public static string? ExtractItemId(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var parts = value.Split('|');
        return (parts.Length == 7 && parts[0] == "p" || parts.Length == 8 && parts[0] == "c" || parts.Length == 11 && parts[0] == "c")
            ? parts[1]
            : null;
    }

    private static bool TryParseOptionalDouble(string value, out double? result)
    {
        if (string.IsNullOrEmpty(value))
        {
            result = null;
            return true;
        }

        var success = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed);
        result = success ? parsed : null;
        return success;
    }

    private static string[]? Split(string? value, int expectedLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
        {
            return null;
        }

        var parts = value.Split('|');
        return parts.Length == expectedLength ? parts : null;
    }

    private static string Guard(string value)
    {
        if (value.Length > MaxLength)
        {
            throw new InvalidOperationException($"Ledger receipt exceeds {MaxLength} characters ({value.Length}).");
        }

        return value;
    }

    public sealed record PurchaseReceipt(
        string ItemId,
        uint Quantity,
        long Galleons,
        long Tickets,
        long Version,
        ErrorCode ErrorCode)
    {
        public WalletDto ToWallet(Guid playerId, DateTimeOffset updatedAtUtc) =>
            new(playerId, Galleons, Tickets, Version, updatedAtUtc);
    }

    public sealed record ConsumeReceipt(
        string ItemId,
        uint Quantity,
        int Remaining,
        long Galleons,
        long Tickets,
        long Version,
        double? ManaCurrent = null,
        double? ManaMax = null,
        double? ManaRestored = null)
    {
        public WalletDto ToWallet(Guid playerId, DateTimeOffset updatedAtUtc) =>
            new(playerId, Galleons, Tickets, Version, updatedAtUtc);
    }

    public sealed record TicketsReceipt(long Galleons, long Tickets, long Version, string CallerReferenceId)
    {
        public WalletDto ToWallet(Guid playerId, DateTimeOffset updatedAtUtc) =>
            new(playerId, Galleons, Tickets, Version, updatedAtUtc);
    }

    public sealed record SpendReceipt(long Galleons, long Tickets, long Version, string CallerReferenceId)
    {
        public WalletDto ToWallet(Guid playerId, DateTimeOffset updatedAtUtc) =>
            new(playerId, Galleons, Tickets, Version, updatedAtUtc);
    }

    public sealed record GrantReceipt(long Galleons, long Tickets, long Version)
    {
        public WalletDto ToWallet(Guid playerId, DateTimeOffset updatedAtUtc) =>
            new(playerId, Galleons, Tickets, Version, updatedAtUtc);
    }

    public sealed record PaymentReceipt(Guid OrderId, long Galleons, long Tickets, long Version)
    {
        public WalletDto ToWallet(Guid playerId, DateTimeOffset updatedAtUtc) =>
            new(playerId, Galleons, Tickets, Version, updatedAtUtc);
    }
}
