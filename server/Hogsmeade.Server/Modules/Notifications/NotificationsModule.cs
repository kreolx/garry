using System.Globalization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Notifications;

public interface INotificationsModule;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<INotificationsModule, NotificationsModuleMarker>();
        services.Configure<VkNotifyOptions>(options =>
        {
            var section = configuration.GetSection("VkNotify");
            options.Enabled = bool.TryParse(section["Enabled"], out var enabled) && enabled;
            options.AccessToken = section["AccessToken"];
            options.PeerId = long.TryParse(section["PeerId"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var peerId)
                ? peerId
                : 0;
            options.GroupId = long.TryParse(section["GroupId"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var groupId) && groupId > 0
                ? groupId
                : null;

            var baseUrl = section["BaseUrl"];
            options.BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? VkNotifyOptions.DefaultBaseUrl : baseUrl;
            var apiVersion = section["ApiVersion"];
            options.ApiVersion = string.IsNullOrWhiteSpace(apiVersion) ? VkNotifyOptions.DefaultApiVersion : apiVersion;
            options.NotifyOnStartup = !bool.TryParse(section["NotifyOnStartup"], out var notifyOnStartup) || notifyOnStartup;
            options.QueueCapacity = int.TryParse(section["QueueCapacity"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var queueCapacity)
                ? queueCapacity
                : 100;
            options.MaxAttempts = int.TryParse(section["MaxAttempts"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxAttempts)
                ? maxAttempts
                : 3;
            options.RetryDelayMilliseconds = int.TryParse(section["RetryDelayMilliseconds"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var retryDelay)
                ? retryDelay
                : 1000;
        });
        services.TryAddSingleton<VkNotificationQueue>();
        services.AddHttpClient<IVkMessageSender, VkMessageClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddSingleton<IGameEventNotifier, VkGameEventNotifier>();
        services.AddHostedService<VkNotificationDispatcher>();
        return services;
    }

    private sealed class NotificationsModuleMarker : INotificationsModule;
}
