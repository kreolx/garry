namespace Hogsmeade.Server.Modules.Auth;

public sealed class VkIdOptions
{
    public const string DefaultAuthority = "https://id.vk.ru";
    public const string DefaultScope = "vkid.personal_info";

    public bool Enabled { get; set; }
    public string? ClientId { get; set; }
    public string? ServiceToken { get; set; }
    public string? RedirectUri { get; set; }
    public string Authority { get; set; } = DefaultAuthority;
    public string Scope { get; set; } = DefaultScope;
    public int CorrelationTtlSeconds { get; set; } = 300;

    public bool IsConfigured(IHostEnvironment environment) =>
        Enabled
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ServiceToken)
        && IsValidAuthority(Authority)
        && IsValidRedirectUri(RedirectUri, environment);

    public TimeSpan CorrelationTtl =>
        TimeSpan.FromSeconds(Math.Clamp(CorrelationTtlSeconds, 60, 900));

    public static bool IsValidAuthority(string? authority) =>
        Uri.TryCreate(authority, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, "id.vk.ru", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment);

    public static bool IsValidRedirectUri(string? redirectUri, IHostEnvironment environment)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return environment.IsDevelopment()
            && uri.Scheme == Uri.UriSchemeHttp
            && (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase));
    }
}
