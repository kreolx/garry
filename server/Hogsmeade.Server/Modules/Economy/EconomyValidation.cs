namespace Hogsmeade.Server.Modules.Economy;

public static class EconomyValidation
{
    public const int MaxIdempotencyKeyLength = 128;
    public const int MaxReasonLength = 64;
    public const int MaxReferenceIdLength = 64;

    public static bool IsValidIdempotencyKey(string? key) =>
        !string.IsNullOrWhiteSpace(key)
        && key.Length <= MaxIdempotencyKeyLength
        && key == key.Trim()
        && !key.Any(char.IsControl);

    public static bool IsValidReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason)
        && reason.Length <= MaxReasonLength
        && !reason.Any(char.IsControl);

    public static bool IsValidReferenceId(string? referenceId) =>
        referenceId is null
        || (referenceId.Length <= MaxReferenceIdLength && !referenceId.Any(char.IsControl));
}
