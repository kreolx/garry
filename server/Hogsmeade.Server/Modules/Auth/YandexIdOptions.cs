namespace Hogsmeade.Server.Modules.Auth;

public sealed class YandexIdOptions
{
    public const string DefaultAuthority = "https://oauth.yandex.ru";
    public const string DefaultUserInfoUrl = "https://login.yandex.ru/info";
    public const string DefaultScope = "";

    public bool Enabled { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? RedirectUri { get; set; }
    public string Authority { get; set; } = DefaultAuthority;
    public string UserInfoUrl { get; set; } = DefaultUserInfoUrl;
    public string Scope { get; set; } = DefaultScope;
    public int CorrelationTtlSeconds { get; set; } = 300;

    public bool IsConfigured(IHostEnvironment environment) =>
        Enabled
        && !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && IsValidAuthority(Authority)
        && IsValidUserInfoUrl(UserInfoUrl)
        && IsValidRedirectUri(RedirectUri, environment);

    public TimeSpan CorrelationTtl =>
        TimeSpan.FromSeconds(Math.Clamp(CorrelationTtlSeconds, 60, 900));

    public static bool IsValidAuthority(string? authority) =>
        Uri.TryCreate(authority, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, "oauth.yandex.ru", StringComparison.OrdinalIgnoreCase)
        && (uri.AbsolutePath.Length == 0 || uri.AbsolutePath == "/")
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment);

    public static bool IsValidUserInfoUrl(string? userInfoUrl) =>
        Uri.TryCreate(userInfoUrl, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, "login.yandex.ru", StringComparison.OrdinalIgnoreCase)
        && (uri.AbsolutePath is "/info" or "/info/")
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
