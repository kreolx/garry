using System.Globalization;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Notifications;

public sealed record PaymentEventNotification(
    Guid OrderId,
    string Provider,
    long GalleonsAmount,
    long AmountMinorUnits,
    string Currency,
    string? PackageTitle = null,
    bool IsTestMode = false);

public interface IGameEventNotifier
{
    void PaymentCompleted(PaymentEventNotification payment);
    void PaymentRefunded(PaymentEventNotification payment);
    void NotifyText(string text);
}

public sealed class NullGameEventNotifier : IGameEventNotifier
{
    public void PaymentCompleted(PaymentEventNotification payment)
    {
    }

    public void PaymentRefunded(PaymentEventNotification payment)
    {
    }

    public void NotifyText(string text)
    {
    }
}

public sealed class VkGameEventNotifier(
    VkNotificationQueue queue,
    IOptions<VkNotifyOptions> options) : IGameEventNotifier
{
    public void PaymentCompleted(PaymentEventNotification payment)
    {
        if (!options.Value.IsConfigured)
        {
            return;
        }

        queue.Enqueue(FormatPayment("💰 Новая оплата", false, payment));
    }

    public void PaymentRefunded(PaymentEventNotification payment)
    {
        if (!options.Value.IsConfigured)
        {
            return;
        }

        queue.Enqueue(FormatPayment("↩️ Возврат платежа", true, payment));
    }

    public void NotifyText(string text)
    {
        if (!options.Value.IsConfigured)
        {
            return;
        }

        queue.Enqueue(text);
    }

    internal static string FormatPayment(string header, bool isRefund, PaymentEventNotification payment)
    {
        var lines = new List<string>(6)
        {
            payment.IsTestMode ? header + " (тест)" : header,
        };

        if (!string.IsNullOrWhiteSpace(payment.PackageTitle))
        {
            lines.Add("Пакет: " + payment.PackageTitle);
        }

        lines.Add("Галлеоны: " + (isRefund ? "-" : "+") + payment.GalleonsAmount.ToString(CultureInfo.InvariantCulture));
        lines.Add("Сумма: " + (payment.AmountMinorUnits / 100m).ToString("0.##", CultureInfo.InvariantCulture) + " " + payment.Currency);
        lines.Add("Провайдер: " + payment.Provider);
        lines.Add("Заказ: " + payment.OrderId.ToString("D"));

        return string.Join('\n', lines);
    }
}
