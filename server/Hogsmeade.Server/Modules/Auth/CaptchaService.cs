using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public sealed class CaptchaOptions
{
    public int TtlSeconds { get; set; } = 300;
    public int CodeLength { get; set; } = 5;
    public int MaxChallenges { get; set; } = 10000;
}

public sealed record CaptchaChallengeDto(string CaptchaId, string Image, int ExpiresInSeconds);

public interface ICaptchaService
{
    CaptchaChallengeDto Issue();
    bool Verify(string? captchaId, string? answer);
}

public sealed class BuiltInCaptchaService : ICaptchaService
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly string[] TextColors = ["#2b3a4a", "#4a2b3a", "#2f4a2b", "#3d2b4a", "#4a3a1f"];

    private readonly CaptchaOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<string, CaptchaEntry> _challenges = new(StringComparer.Ordinal);

    public BuiltInCaptchaService(IOptions<CaptchaOptions> options, TimeProvider timeProvider)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    public CaptchaChallengeDto Issue()
    {
        var ttlSeconds = Math.Clamp(_options.TtlSeconds, 60, 900);
        var codeLength = Math.Clamp(_options.CodeLength, 4, 8);
        var maxChallenges = Math.Max(1, _options.MaxChallenges);
        var now = _timeProvider.GetUtcNow();

        var codeChars = new char[codeLength];
        for (var i = 0; i < codeChars.Length; i++)
        {
            codeChars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        var captchaId = Base64UrlCodec.Encode(RandomNumberGenerator.GetBytes(16));
        var answerBytes = Encoding.UTF8.GetBytes(new string(codeChars));
        var expiresAt = now.AddSeconds(ttlSeconds);

        lock (_gate)
        {
            PruneExpired(now);
            while (_challenges.Count >= maxChallenges)
            {
                RemoveOldest();
            }

            _challenges[captchaId] = new CaptchaEntry(answerBytes, now, expiresAt);
        }

        var image = RenderSvg(codeChars);
        return new CaptchaChallengeDto(captchaId, image, ttlSeconds);
    }

    public bool Verify(string? captchaId, string? answer)
    {
        if (string.IsNullOrWhiteSpace(captchaId))
        {
            return false;
        }

        CaptchaEntry entry;
        lock (_gate)
        {
            if (!_challenges.Remove(captchaId, out var stored))
            {
                return false;
            }

            entry = stored;
        }

        if (entry.ExpiresAtUtc <= _timeProvider.GetUtcNow())
        {
            return false;
        }

        var normalizedAnswer = answer?.Trim().ToUpperInvariant() ?? string.Empty;
        var actualBytes = Encoding.UTF8.GetBytes(normalizedAnswer);
        return entry.AnswerBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(entry.AnswerBytes, actualBytes);
    }

    private void PruneExpired(DateTimeOffset now)
    {
        if (_challenges.Count == 0)
        {
            return;
        }

        var expired = _challenges
            .Where(x => x.Value.ExpiresAtUtc <= now)
            .Select(x => x.Key)
            .ToArray();
        foreach (var key in expired)
        {
            _challenges.Remove(key);
        }
    }

    private void RemoveOldest()
    {
        KeyValuePair<string, CaptchaEntry> oldest = default;
        foreach (var pair in _challenges)
        {
            if (oldest.Value is null || pair.Value.IssuedAtUtc < oldest.Value.IssuedAtUtc)
            {
                oldest = pair;
            }
        }

        if (oldest.Key is not null)
        {
            _challenges.Remove(oldest.Key);
        }
    }

    private static string RenderSvg(ReadOnlySpan<char> code)
    {
        const int width = 200;
        const int height = 64;
        var builder = new StringBuilder(1024);
        builder.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        builder.Append("<rect width=\"200\" height=\"64\" rx=\"6\" fill=\"#f4f1ea\"/>");

        AppendNoise(builder, width, height, 4);
        AppendNoiseDots(builder, width, height, 18);

        var step = 156.0 / code.Length;
        for (var i = 0; i < code.Length; i++)
        {
            var x = 22 + (i * step) + RandomNumberGenerator.GetInt32(-4, 5);
            var y = 39 + RandomNumberGenerator.GetInt32(-6, 7);
            var angle = RandomNumberGenerator.GetInt32(-24, 25);
            var color = TextColors[RandomNumberGenerator.GetInt32(TextColors.Length)];
            var xText = x.ToString("0.#", CultureInfo.InvariantCulture);
            var yText = y.ToString("0.#", CultureInfo.InvariantCulture);
            var angleText = angle.ToString(CultureInfo.InvariantCulture);
            builder.Append(CultureInfo.InvariantCulture,
                $"<text x=\"{xText}\" y=\"{yText}\" transform=\"rotate({angleText} {xText} {yText})\" font-family=\"Verdana, Arial, sans-serif\" font-size=\"30\" font-weight=\"700\" fill=\"{color}\">{code[i]}</text>");
        }

        AppendNoise(builder, width, height, 2);
        builder.Append("</svg>");

        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    private static void AppendNoise(StringBuilder builder, int width, int height, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var x1 = RandomNumberGenerator.GetInt32(0, width / 3);
            var y1 = RandomNumberGenerator.GetInt32(4, height - 4);
            var cx = RandomNumberGenerator.GetInt32(width / 4, width * 3 / 4);
            var cy = RandomNumberGenerator.GetInt32(0, height);
            var x2 = RandomNumberGenerator.GetInt32(width * 2 / 3, width);
            var y2 = RandomNumberGenerator.GetInt32(4, height - 4);
            var color = TextColors[RandomNumberGenerator.GetInt32(TextColors.Length)];
            builder.Append(CultureInfo.InvariantCulture,
                $"<path d=\"M{x1} {y1} Q{cx} {cy} {x2} {y2}\" stroke=\"{color}\" stroke-width=\"1.4\" fill=\"none\" opacity=\"0.55\"/>");
        }
    }

    private static void AppendNoiseDots(StringBuilder builder, int width, int height, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var cx = RandomNumberGenerator.GetInt32(4, width - 4);
            var cy = RandomNumberGenerator.GetInt32(4, height - 4);
            var color = TextColors[RandomNumberGenerator.GetInt32(TextColors.Length)];
            builder.Append(CultureInfo.InvariantCulture,
                $"<circle cx=\"{cx}\" cy=\"{cy}\" r=\"1.3\" fill=\"{color}\" opacity=\"0.45\"/>");
        }
    }

    private sealed record CaptchaEntry(byte[] AnswerBytes, DateTimeOffset IssuedAtUtc, DateTimeOffset ExpiresAtUtc);
}
