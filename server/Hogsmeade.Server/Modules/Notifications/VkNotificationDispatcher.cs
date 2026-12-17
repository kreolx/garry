using System.Globalization;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Notifications;

public sealed class VkNotificationDispatcher(
    VkNotificationQueue queue,
    IVkMessageSender sender,
    IOptions<VkNotifyOptions> options,
    ILogger<VkNotificationDispatcher>? logger = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.IsConfigured)
        {
            return;
        }

        if (options.Value.NotifyOnStartup)
        {
            queue.Enqueue(
                "Хогсмид: сервер запущен ("
                + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
                + ")");
        }

        try
        {
            await foreach (var message in queue.ReadAllAsync(stoppingToken))
            {
                await DispatchWithRetriesAsync(message, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task DispatchWithRetriesAsync(VkNotificationMessage message, CancellationToken cancellationToken)
    {
        var attempts = Math.Clamp(options.Value.MaxAttempts, 1, 10);

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await sender.SendMessageAsync(message.Text, message.RandomId, cancellationToken);
                return;
            }
            catch (VkMessageException ex)
            {
                logger?.LogWarning(
                    "VK notification delivery failed (attempt {Attempt}/{MaxAttempts}): {SafeCode}",
                    attempt,
                    attempts,
                    ex.SafeCode);

                if (!ex.IsTransient || attempt == attempts)
                {
                    return;
                }

                var delayMilliseconds = Math.Max(0, options.Value.RetryDelayMilliseconds) * attempt;
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(delayMilliseconds), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Unexpected error while delivering VK notification.");
                return;
            }
        }
    }
}
