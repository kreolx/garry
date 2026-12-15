using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public sealed record VkIdCorrelation(
    string State,
    string Nonce,
    string CodeVerifier,
    string RedirectUri,
    string ReturnTo,
    DateTimeOffset IssuedAtUtc);

public sealed class VkIdCorrelationStore(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<VkIdOptions> options,
    IHostEnvironment environment)
{
    public const string CookieName = "hogsmeade_vk_correlation";
    private const string CookiePath = "/api/auth/vk";

    private const int MaxConsumedStates = 10_000;
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector("Hogsmeade.Auth.VkId.Correlation.v1");
    private readonly object _consumedGate = new();
    private readonly Dictionary<string, DateTimeOffset> _consumedStates = new(StringComparer.Ordinal);

    public void Issue(HttpContext context, VkIdCorrelation correlation)
    {
        PruneConsumedStates(DateTimeOffset.UtcNow);
        var payload = JsonSerializer.SerializeToUtf8Bytes(correlation);
        var protectedValue = Base64UrlCodec.Encode(_protector.Protect(payload));
        var ttl = options.Value.CorrelationTtl;

        context.Response.Cookies.Append(CookieName, protectedValue, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = !environment.IsDevelopment(),
            Path = CookiePath,
            MaxAge = ttl,
            Expires = DateTimeOffset.UtcNow.Add(ttl),
            IsEssential = true,
        });
    }

    public VkIdCorrelation? ReadAndDelete(HttpContext context)
    {
        var raw = context.Request.Cookies[CookieName];
        Delete(context);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var payload = _protector.Unprotect(Base64UrlCodec.Decode(raw));
            var correlation = JsonSerializer.Deserialize<VkIdCorrelation>(payload);
            if (correlation is null
                || string.IsNullOrWhiteSpace(correlation.State)
                || string.IsNullOrWhiteSpace(correlation.Nonce)
                || string.IsNullOrWhiteSpace(correlation.CodeVerifier)
                || string.IsNullOrWhiteSpace(correlation.RedirectUri))
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            var age = now - correlation.IssuedAtUtc;
            if (age < TimeSpan.FromMinutes(-1) || age > options.Value.CorrelationTtl)
            {
                return null;
            }

            lock (_consumedGate)
            {
                if (_consumedStates.ContainsKey(correlation.State))
                {
                    return null;
                }

                if (_consumedStates.Count >= MaxConsumedStates)
                {
                    _consumedStates.Clear();
                }

                _consumedStates[correlation.State] = correlation.IssuedAtUtc + options.Value.CorrelationTtl;
            }

            return correlation;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    private void PruneConsumedStates(DateTimeOffset now)
    {
        lock (_consumedGate)
        {
            if (_consumedStates.Count == 0)
            {
                return;
            }

            var expired = _consumedStates.Where(x => x.Value <= now).Select(x => x.Key).ToArray();
            foreach (var key in expired)
            {
                _consumedStates.Remove(key);
            }
        }
    }

    private void Delete(HttpContext context) =>
        context.Response.Cookies.Delete(CookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = !environment.IsDevelopment(),
            Path = CookiePath,
            IsEssential = true,
        });

    public static bool FixedTimeEquals(string? expected, string? actual)
    {
        if (expected is null || actual is null)
        {
            return false;
        }

        var expectedBytes = System.Text.Encoding.UTF8.GetBytes(expected);
        var actualBytes = System.Text.Encoding.UTF8.GetBytes(actual);
        return expectedBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
