namespace Hogsmeade.Server.Modules.Auth;

public sealed class P1SmsOptions
{
    public string? ApiKey { get; set; }
    public string BaseUrl { get; set; } = "https://admin.p1sms.ru";
    public string Channel { get; set; } = "digit";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey)
        && Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
