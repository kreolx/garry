using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Notifications;

public sealed record VkNotificationMessage(string Text, int RandomId);

public sealed class VkNotificationQueue(IOptions<VkNotifyOptions> options)
{
    private readonly Channel<VkNotificationMessage> _channel = Channel.CreateBounded<VkNotificationMessage>(
        new BoundedChannelOptions(Math.Clamp(options.Value.QueueCapacity, 1, 1000))
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    public bool Enqueue(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var message = new VkNotificationMessage(text, Random.Shared.Next(1, int.MaxValue));
        return _channel.Writer.TryWrite(message);
    }

    public IAsyncEnumerable<VkNotificationMessage> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    public int PendingCount => _channel.Reader.Count;
}
