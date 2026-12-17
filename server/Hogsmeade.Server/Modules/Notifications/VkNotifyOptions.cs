namespace Hogsmeade.Server.Modules.Notifications;

public sealed class VkNotifyOptions
{
    public const string DefaultBaseUrl = "https://api.vk.ru/method";
    public const string DefaultApiVersion = "5.199";
    public const int MaxMessageLength = 9000;

    public bool Enabled { get; set; }
    public string? AccessToken { get; set; }
    public long PeerId { get; set; }
    public long? GroupId { get; set; }
    public string BaseUrl { get; set; } = DefaultBaseUrl;
    public string ApiVersion { get; set; } = DefaultApiVersion;
    public bool NotifyOnStartup { get; set; } = true;
    public int QueueCapacity { get; set; } = 100;
    public int MaxAttempts { get; set; } = 3;
    public int RetryDelayMilliseconds { get; set; } = 1000;

    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(AccessToken)
        && PeerId != 0
        && Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
