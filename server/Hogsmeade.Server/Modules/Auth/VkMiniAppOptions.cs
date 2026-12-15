namespace Hogsmeade.Server.Modules.Auth;

public sealed class VkMiniAppOptions
{
    public bool Enabled { get; set; }
    public string? AppId { get; set; }
    public string? Secret { get; set; }
    public int LaunchParamsMaxAgeHours { get; set; } = 24;
    public string[] AllowedOrigins { get; set; } = [];

    public bool IsConfigured =>
        Enabled
        && !string.IsNullOrWhiteSpace(AppId)
        && !string.IsNullOrWhiteSpace(Secret);
}
