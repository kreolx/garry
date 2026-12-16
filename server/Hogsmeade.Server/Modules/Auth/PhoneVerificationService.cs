using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public enum PhoneAuthError
{
    None,
    InvalidPhone,
    InvalidCaptcha,
    RateLimited,
    ProviderUnavailable,
    InvalidCode,
    CodeExpired,
    TooManyAttempts,
}

public sealed record PhoneSendCodeResult(
    bool Success,
    PhoneAuthError Error,
    string? Message = null,
    int? RetryAfterSeconds = null,
    int? ExpiresInSeconds = null,
    int? ResendAfterSeconds = null);

public sealed record PhoneVerifyResult(
    bool Success,
    PhoneAuthError Error,
    string? Message = null,
    int? RetryAfterSeconds = null,
    int? AttemptsRemaining = null,
    string? NormalizedPhone = null);

public interface IPhoneVerificationService
{
    Task<PhoneSendCodeResult> SendCodeAsync(
        string? rawPhone,
        string? captchaId,
        string? captchaAnswer,
        string? remoteIp,
        CancellationToken cancellationToken = default);

    Task<PhoneVerifyResult> VerifyCodeAsync(
        string? rawPhone,
        string? code,
        CancellationToken cancellationToken = default);
}

public sealed class PhoneVerificationService : IPhoneVerificationService
{
    private const string DefaultIpKey = "unknown";
    private readonly PhoneAuthOptions _options;
    private readonly P1SmsOptions _p1smsOptions;
    private readonly ICaptchaService _captcha;
    private readonly IPhoneSmsSender _smsSender;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PhoneVerificationService>? _logger;

    private readonly int _codeLength;
    private readonly int _codeTtlSeconds;
    private readonly int _resendCooldownSeconds;
    private readonly int _maxVerifyAttempts;
    private readonly int _maxCodesPerPhone;
    private readonly int _maxCodesPerIp;
    private readonly TimeSpan _rateWindow;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, VerificationRecord> _codes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SendWindow> _phoneWindows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SendWindow> _ipWindows = new(StringComparer.Ordinal);
    private int _operationsSincePrune;

    public PhoneVerificationService(
        IOptions<PhoneAuthOptions> options,
        IOptions<P1SmsOptions> p1smsOptions,
        ICaptchaService captcha,
        IPhoneSmsSender smsSender,
        TimeProvider timeProvider,
        ILogger<PhoneVerificationService>? logger = null)
    {
        _options = options.Value;
        _p1smsOptions = p1smsOptions.Value;
        _captcha = captcha;
        _smsSender = smsSender;
        _timeProvider = timeProvider;
        _logger = logger;

        _codeLength = Math.Clamp(_options.CodeLength, 4, 8);
        _codeTtlSeconds = Math.Clamp(_options.CodeTtlSeconds, 60, 900);
        _resendCooldownSeconds = Math.Clamp(_options.ResendCooldownSeconds, 0, 3600);
        _maxVerifyAttempts = Math.Clamp(_options.MaxVerifyAttempts, 1, 20);
        _maxCodesPerPhone = Math.Max(1, _options.MaxCodesPerPhone);
        _maxCodesPerIp = Math.Max(1, _options.MaxCodesPerIp);
        _rateWindow = TimeSpan.FromMinutes(Math.Clamp(_options.RateWindowMinutes, 1, 1440));
    }

    public async Task<PhoneSendCodeResult> SendCodeAsync(
        string? rawPhone,
        string? captchaId,
        string? captchaAnswer,
        string? remoteIp,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured(_p1smsOptions))
        {
            return new PhoneSendCodeResult(
                false,
                PhoneAuthError.ProviderUnavailable,
                "Вход по телефону временно недоступен. Попробуйте другой способ входа.");
        }

        if (!PhoneNumberNormalizer.TryNormalize(rawPhone, out var phone))
        {
            return new PhoneSendCodeResult(
                false,
                PhoneAuthError.InvalidPhone,
                "Введите корректный номер телефона.");
        }

        if (!_captcha.Verify(captchaId, captchaAnswer))
        {
            return new PhoneSendCodeResult(
                false,
                PhoneAuthError.InvalidCaptcha,
                "Неверный или устаревший код с картинки. Попробуйте ещё раз.");
        }

        var ip = string.IsNullOrWhiteSpace(remoteIp) ? DefaultIpKey : remoteIp;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (++_operationsSincePrune >= 32)
            {
                _operationsSincePrune = 0;
                PruneExpired(now);
            }

            var phoneWindow = GetOrCreateWindow(_phoneWindows, phone);
            var ipWindow = GetOrCreateWindow(_ipWindows, ip);
            PruneWindow(phoneWindow, now);
            PruneWindow(ipWindow, now);

            if (phoneWindow.LockoutUntilUtc is { } lockoutUntil && lockoutUntil > now)
            {
                var retryAfter = CeilSeconds(lockoutUntil - now);
                return new PhoneSendCodeResult(
                    false,
                    PhoneAuthError.RateLimited,
                    $"Слишком много попыток. Повторите отправку кода через {retryAfter} сек.",
                    RetryAfterSeconds: retryAfter);
            }

            if (_resendCooldownSeconds > 0 && phoneWindow.LastSentAtUtc is { } lastSentAt)
            {
                var cooldown = TimeSpan.FromSeconds(_resendCooldownSeconds);
                if (now - lastSentAt < cooldown)
                {
                    var retryAfter = CeilSeconds(cooldown - (now - lastSentAt));
                    return new PhoneSendCodeResult(
                        false,
                        PhoneAuthError.RateLimited,
                        $"Код уже отправлен. Повторная отправка будет доступна через {retryAfter} сек.",
                        RetryAfterSeconds: retryAfter);
                }
            }

            if (phoneWindow.SentAtUtc.Count >= _maxCodesPerPhone)
            {
                var retryAfter = CeilSeconds(phoneWindow.SentAtUtc.Peek() + _rateWindow - now);
                return new PhoneSendCodeResult(
                    false,
                    PhoneAuthError.RateLimited,
                    "Превышен лимит отправки SMS на этот номер. Попробуйте позже.",
                    RetryAfterSeconds: retryAfter);
            }

            if (ipWindow.SentAtUtc.Count >= _maxCodesPerIp)
            {
                var retryAfter = CeilSeconds(ipWindow.SentAtUtc.Peek() + _rateWindow - now);
                return new PhoneSendCodeResult(
                    false,
                    PhoneAuthError.RateLimited,
                    "Превышен лимит отправки SMS. Попробуйте позже.",
                    RetryAfterSeconds: retryAfter);
            }

            var code = GenerateCode(_codeLength);
            var ttlMinutes = Math.Max(1, (int)Math.Ceiling(_codeTtlSeconds / 60.0));
            var text = $"Код входа в Зимний Хогсмид: {code}. Действует {ttlMinutes} мин. Никому не сообщайте код.";

            try
            {
                await _smsSender.SendSmsAsync(phone, text, cancellationToken);
            }
            catch (PhoneSmsException ex)
            {
                _logger?.LogWarning("Phone SMS send failed with provider code {SafeCode}.", ex.SafeCode);
                return ProviderUnavailableSendResult();
            }
            catch (HttpRequestException)
            {
                _logger?.LogWarning("Phone SMS send failed due to an upstream HTTP error.");
                return ProviderUnavailableSendResult();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger?.LogWarning("Phone SMS send timed out.");
                return ProviderUnavailableSendResult();
            }

            var salt = RandomNumberGenerator.GetBytes(16);
            _codes[phone] = new VerificationRecord(salt, HashCode(salt, code), 0, now, now.AddSeconds(_codeTtlSeconds));
            phoneWindow.SentAtUtc.Enqueue(now);
            phoneWindow.LastSentAtUtc = now;
            ipWindow.SentAtUtc.Enqueue(now);
            ipWindow.LastSentAtUtc = now;

            return new PhoneSendCodeResult(
                true,
                PhoneAuthError.None,
                ExpiresInSeconds: _codeTtlSeconds,
                ResendAfterSeconds: _resendCooldownSeconds);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PhoneVerifyResult> VerifyCodeAsync(
        string? rawPhone,
        string? code,
        CancellationToken cancellationToken = default)
    {
        if (!PhoneNumberNormalizer.TryNormalize(rawPhone, out var phone))
        {
            return new PhoneVerifyResult(
                false,
                PhoneAuthError.InvalidPhone,
                "Введите корректный номер телефона.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (!_codes.TryGetValue(phone, out var record))
            {
                return new PhoneVerifyResult(
                    false,
                    PhoneAuthError.CodeExpired,
                    "Код не найден или истёк. Запросите новый код.");
            }

            if (now >= record.ExpiresAtUtc)
            {
                _codes.Remove(phone);
                return new PhoneVerifyResult(
                    false,
                    PhoneAuthError.CodeExpired,
                    "Срок действия кода истёк. Запросите новый код.");
            }

            if (_phoneWindows.TryGetValue(phone, out var phoneWindow)
                && phoneWindow.LockoutUntilUtc is { } lockoutUntil
                && lockoutUntil > now)
            {
                return new PhoneVerifyResult(
                    false,
                    PhoneAuthError.TooManyAttempts,
                    "Слишком много неверных попыток. Повторите попытку позже.",
                    RetryAfterSeconds: CeilSeconds(lockoutUntil - now));
            }

            var provided = code?.Trim() ?? string.Empty;
            var isWellFormed = provided.Length == _codeLength && IsDigits(provided);
            var candidateHash = HashCode(record.Salt, provided);
            var isMatch = CryptographicOperations.FixedTimeEquals(record.Hash, candidateHash) && isWellFormed;
            if (isMatch)
            {
                _codes.Remove(phone);
                if (_phoneWindows.TryGetValue(phone, out var state))
                {
                    state.LockoutUntilUtc = null;
                }

                return new PhoneVerifyResult(true, PhoneAuthError.None, NormalizedPhone: phone);
            }

            record.Attempts++;
            if (record.Attempts >= _maxVerifyAttempts)
            {
                _codes.Remove(phone);
                phoneWindow ??= GetOrCreateWindow(_phoneWindows, phone);
                var lockoutDuration = TimeSpan.FromSeconds(_resendCooldownSeconds);
                phoneWindow.LockoutUntilUtc = now.Add(lockoutDuration);
                return new PhoneVerifyResult(
                    false,
                    PhoneAuthError.TooManyAttempts,
                    "Превышено число попыток ввода кода. Запросите новый код позже.",
                    RetryAfterSeconds: _resendCooldownSeconds);
            }

            var attemptsRemaining = _maxVerifyAttempts - record.Attempts;
            return new PhoneVerifyResult(
                false,
                PhoneAuthError.InvalidCode,
                $"Неверный код. Осталось попыток: {attemptsRemaining}.",
                AttemptsRemaining: attemptsRemaining);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PhoneSendCodeResult ProviderUnavailableSendResult() =>
        new(false, PhoneAuthError.ProviderUnavailable, "Не удалось отправить SMS. Попробуйте позже.");

    private static SendWindow GetOrCreateWindow(Dictionary<string, SendWindow> windows, string key)
    {
        if (!windows.TryGetValue(key, out var window))
        {
            window = new SendWindow();
            windows[key] = window;
        }

        return window;
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var expiredCodes = _codes.Where(x => x.Value.ExpiresAtUtc <= now).Select(x => x.Key).ToArray();
        foreach (var key in expiredCodes)
        {
            _codes.Remove(key);
        }

        PruneWindows(_phoneWindows, now);
        PruneWindows(_ipWindows, now);
    }

    private void PruneWindows(Dictionary<string, SendWindow> windows, DateTimeOffset now)
    {
        var staleKeys = new List<string>();
        foreach (var (key, window) in windows)
        {
            PruneWindow(window, now);
            var hasActiveLockout = window.LockoutUntilUtc is { } lockout && lockout > now;
            var withinCooldown = window.LastSentAtUtc is { } lastSent
                && now - lastSent < TimeSpan.FromSeconds(_resendCooldownSeconds);
            if (window.SentAtUtc.Count == 0 && !hasActiveLockout && !withinCooldown)
            {
                staleKeys.Add(key);
            }
        }

        foreach (var key in staleKeys)
        {
            windows.Remove(key);
        }
    }

    private void PruneWindow(SendWindow window, DateTimeOffset now)
    {
        var threshold = now - _rateWindow;
        while (window.SentAtUtc.Count > 0 && window.SentAtUtc.Peek() <= threshold)
        {
            window.SentAtUtc.Dequeue();
        }

        if (window.LockoutUntilUtc is { } lockout && lockout <= now)
        {
            window.LockoutUntilUtc = null;
        }
    }

    private static string GenerateCode(int length)
    {
        Span<char> chars = stackalloc char[length];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)('0' + RandomNumberGenerator.GetInt32(0, 10));
        }

        return new string(chars);
    }

    private static bool IsDigits(string value)
    {
        foreach (var c in value)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static byte[] HashCode(byte[] salt, string code)
    {
        var codeBytes = Encoding.UTF8.GetBytes(code);
        var buffer = new byte[salt.Length + codeBytes.Length];
        salt.CopyTo(buffer, 0);
        codeBytes.CopyTo(buffer, salt.Length);
        return SHA256.HashData(buffer);
    }

    private static int CeilSeconds(TimeSpan remaining) =>
        Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));

    private sealed class VerificationRecord(
        byte[] salt,
        byte[] hash,
        int attempts,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        public byte[] Salt { get; } = salt;
        public byte[] Hash { get; } = hash;
        public int Attempts { get; set; } = attempts;
        public DateTimeOffset CreatedAtUtc { get; } = createdAtUtc;
        public DateTimeOffset ExpiresAtUtc { get; } = expiresAtUtc;
    }

    private sealed class SendWindow
    {
        public Queue<DateTimeOffset> SentAtUtc { get; } = new();
        public DateTimeOffset? LastSentAtUtc { get; set; }
        public DateTimeOffset? LockoutUntilUtc { get; set; }
    }
}
