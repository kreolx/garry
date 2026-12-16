namespace Hogsmeade.Server.Persistence.Entities;

public enum PaymentOrderStatus
{
    Pending = 0,
    Completed = 1,
    Failed = 2,
    Cancelled = 3,
    Refunded = 4,
}

public sealed class PaymentOrder
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? ProviderPaymentId { get; set; }
    public string? ConfirmationUrl { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public long GalleonsAmount { get; set; }
    public long AmountMinorUnits { get; set; }
    public string Currency { get; set; } = "RUB";
    public long? VotesAmount { get; set; }
    public long? AppOrderId { get; set; }
    public string? ExternalItemId { get; set; }
    public string? ExternalUserId { get; set; }
    public string? ProviderItemId { get; set; }
    public bool? IsTestMode { get; set; }
    public PaymentOrderStatus Status { get; set; } = PaymentOrderStatus.Pending;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset? RefundedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
