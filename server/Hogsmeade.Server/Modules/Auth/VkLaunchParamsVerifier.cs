using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hogsmeade.Server.Modules.Auth;

public sealed record VkLaunchParamsResult(
    bool IsValid,
    long? UserId = null,
    long? AppId = null,
    string? Platform = null,
    string? ErrorMessage = null);

public sealed class VkLaunchParamsVerifier(TimeProvider timeProvider)
{
    public const int MaxLaunchParamsLength = 8192;
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    public VkLaunchParamsResult Verify(
        string? rawQuery,
        string expectedAppId,
        string secret,
        TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(rawQuery) || rawQuery.Length > MaxLaunchParamsLength)
        {
            return Invalid("Параметры запуска отсутствуют или превышают допустимую длину.");
        }

        var query = rawQuery[0] == '?' ? rawQuery[1..] : rawQuery;
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var segment in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = segment.IndexOf('=');
            var rawKey = separator >= 0 ? segment[..separator] : segment;
            var rawValue = separator >= 0 ? segment[(separator + 1)..] : string.Empty;
            var key = Decode(rawKey);
            var value = Decode(rawValue);
            if (!parameters.TryAdd(key, value))
            {
                return Invalid($"Повторяющийся параметр запуска '{key}'.");
            }
        }

        if (!parameters.TryGetValue("sign", out var providedSign) || string.IsNullOrWhiteSpace(providedSign))
        {
            return Invalid("Параметр запуска 'sign' отсутствует.");
        }

        var signedParameters = parameters
            .Where(x => x.Key.StartsWith("vk_", StringComparison.Ordinal))
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ToArray();
        if (signedParameters.Length == 0)
        {
            return Invalid("Не переданы параметры запуска с префиксом 'vk_'.");
        }

        var canonicalQuery = string.Join("&", signedParameters.Select(x => $"{Encode(x.Key)}={Encode(x.Value)}"));
        var expectedSign = ComputeSign(canonicalQuery, secret);
        if (!VkIdCorrelationStore.FixedTimeEquals(expectedSign, providedSign))
        {
            return Invalid("Подпись параметров запуска не совпадает.");
        }

        if (!long.TryParse(Get(parameters, "vk_user_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || userId <= 0)
        {
            return Invalid("Параметр запуска 'vk_user_id' некорректен.");
        }

        if (!long.TryParse(Get(parameters, "vk_app_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var appId) || appId <= 0)
        {
            return Invalid("Параметр запуска 'vk_app_id' некорректен.");
        }

        if (!long.TryParse(expectedAppId, NumberStyles.None, CultureInfo.InvariantCulture, out var expectedAppIdValue) || appId != expectedAppIdValue)
        {
            return Invalid("Параметр запуска 'vk_app_id' не соответствует настроенному приложению.");
        }

        var now = timeProvider.GetUtcNow();
        if (!parameters.TryGetValue("vk_ts", out var rawTimestamp) || string.IsNullOrWhiteSpace(rawTimestamp))
        {
            return Invalid("Параметр запуска 'vk_ts' обязателен.");
        }

        if (!long.TryParse(rawTimestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unixSeconds)
            || unixSeconds <= 0
            || unixSeconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return Invalid("Параметр запуска 'vk_ts' некорректен.");
        }

        var timestamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        if (timestamp - now > MaxClockSkew || now - timestamp > maxAge)
        {
            return Invalid("Временная метка параметров запуска истекла или находится слишком далеко в будущем.");
        }

        return new VkLaunchParamsResult(true, userId, appId, Get(parameters, "vk_platform"));
    }

    public static string ComputeSign(string canonicalQuery, string secret)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var dataBytes = Encoding.UTF8.GetBytes(canonicalQuery);
        var digest = HMACSHA256.HashData(keyBytes, dataBytes);
        return Convert.ToBase64String(digest)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string? Get(IReadOnlyDictionary<string, string> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? value : null;

    private static string Decode(string value) =>
        Uri.UnescapeDataString(value.Replace("+", "%20", StringComparison.Ordinal));

    private static string Encode(string value) =>
        Uri.EscapeDataString(value);

    private static VkLaunchParamsResult Invalid(string message) => new(false, ErrorMessage: message);
}
