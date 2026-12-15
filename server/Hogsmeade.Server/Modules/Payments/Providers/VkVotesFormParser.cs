using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public static class VkVotesFormParser
{
    public const int MaxBodyBytes = 65_536;

    public static async Task<Dictionary<string, string>?> ReadFormAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength is > MaxBodyBytes)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(request.ContentType)
            && !request.ContentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
            && !request.ContentType.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            return null;
        }

        string rawBody;
        try
        {
            rawBody = new UTF8Encoding(false, true).GetString(buffer.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        return Parse(rawBody);
    }

    public static Dictionary<string, string>? Parse(string rawBody)
    {
        if (string.IsNullOrEmpty(rawBody) || rawBody.Length > MaxBodyBytes)
        {
            return null;
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in rawBody.Split('&'))
        {
            if (pair.Length == 0)
            {
                continue;
            }

            var separator = pair.IndexOf('=');
            var rawKey = separator >= 0 ? pair[..separator] : pair;
            var rawValue = separator >= 0 ? pair[(separator + 1)..] : string.Empty;

            string key;
            string value;
            try
            {
                key = PhpUrlDecode(rawKey);
                value = PhpUrlDecode(rawValue);
            }
            catch (FormatException)
            {
                return null;
            }

            if (key.Length == 0 || !parameters.TryAdd(key, value))
            {
                return null;
            }
        }

        return parameters.Count == 0 ? null : parameters;
    }

    public static bool VerifySignature(IReadOnlyDictionary<string, string> parameters, string secret)
    {
        if (!parameters.TryGetValue("sig", out var providedSignature)
            || providedSignature.Length != 32
            || !providedSignature.All(Uri.IsHexDigit))
        {
            return false;
        }

        var computed = ComputeSignature(parameters, secret);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(computed),
            Encoding.ASCII.GetBytes(providedSignature.ToLowerInvariant()));
    }

    public static string ComputeSignature(IReadOnlyDictionary<string, string> parameters, string secret)
    {
        var concatenated = string.Concat(
            parameters
                .Where(x => !string.Equals(x.Key, "sig", StringComparison.Ordinal))
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => $"{x.Key}={x.Value}")) + secret;

        var digest = MD5.HashData(Encoding.UTF8.GetBytes(concatenated));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    public static string PhpUrlDecode(string raw)
    {
        if (!raw.Contains('%') && !raw.Contains('+') && IsAscii(raw))
        {
            return raw;
        }

        using var bytes = new MemoryStream(raw.Length);
        Span<byte> encoded = stackalloc byte[4];
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '+')
            {
                bytes.WriteByte(0x20);
            }
            else if (ch == '%')
            {
                if (i + 2 >= raw.Length
                    || !byte.TryParse(raw.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
                {
                    throw new FormatException("Invalid percent-encoding.");
                }

                bytes.WriteByte(hex);
                i += 2;
            }
            else if (ch < 0x80)
            {
                bytes.WriteByte((byte)ch);
            }
            else
            {
                var rune = char.IsHighSurrogate(ch) && i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1])
                    ? new Rune(ch, raw[++i])
                    : char.IsSurrogate(ch) ? throw new FormatException("Invalid surrogate.") : new Rune(ch);
                var written = rune.EncodeToUtf8(encoded);
                bytes.Write(encoded[..written]);
            }
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("Invalid UTF-8 sequence.", ex);
        }
    }

    private static bool IsAscii(string value)
    {
        foreach (var ch in value)
        {
            if (ch >= 0x80)
            {
                return false;
            }
        }

        return true;
    }
}
