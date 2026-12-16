using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Modules.Auth;

public static class PasswordAuthConstants
{
    public const string ProviderName = "password";
    public const string InvalidCredentialsError = "invalid_credentials";
    public const string InvalidCredentialsMessage = "Неверный логин или пароль.";
}

public sealed record PasswordLoginResult(bool Success, Account? Account = null, string? Error = null, string? Message = null);

public interface IPasswordAuthService
{
    Task<PasswordLoginResult> LoginAsync(string? rawLogin, string? rawPassword, CancellationToken cancellationToken = default);
}

public sealed class PasswordAuthService(
    IAccountStore accountStore,
    ILogger<PasswordAuthService>? logger = null) : IPasswordAuthService
{
    private const int MaxLoginLength = 128;

    private static readonly Lazy<string> DummyHash = new(
        () => PasswordCredentialHasher.HashPassword("dummy-password-for-timing-mitigation"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool TryNormalizeLogin(string? rawLogin, out string normalizedLogin)
    {
        normalizedLogin = string.Empty;
        if (string.IsNullOrWhiteSpace(rawLogin))
        {
            return false;
        }

        var trimmed = rawLogin.Trim().ToLowerInvariant();
        if (trimmed.Length == 0 || trimmed.Length > MaxLoginLength)
        {
            return false;
        }

        foreach (var c in trimmed)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return false;
            }
        }

        normalizedLogin = trimmed;
        return true;
    }

    public async Task<PasswordLoginResult> LoginAsync(
        string? rawLogin,
        string? rawPassword,
        CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeLogin(rawLogin, out var normalizedLogin)
            || string.IsNullOrEmpty(rawPassword)
            || rawPassword.Length > PasswordCredentialHasher.MaxPasswordLength)
        {
            logger?.LogWarning("Password authentication rejected due to invalid input format.");
            return InvalidCredentials();
        }

        var record = await accountStore.FindPasswordAccountAsync(normalizedLogin, cancellationToken);
        if (record is null)
        {
            // Spend comparable CPU time on missing accounts to reduce login enumeration via timing.
            PasswordCredentialHasher.VerifyPassword(rawPassword, DummyHash.Value);
            logger?.LogWarning("Password authentication failed: account not found.");
            return InvalidCredentials();
        }

        if (!PasswordCredentialHasher.VerifyPassword(rawPassword, record.PasswordHash))
        {
            logger?.LogWarning("Password authentication failed for account {AccountId}.", record.Account.Id);
            return InvalidCredentials();
        }

        await accountStore.UpdateLastLoginAsync(record.Account.Id, cancellationToken);
        return new PasswordLoginResult(true, record.Account);
    }

    private static PasswordLoginResult InvalidCredentials() =>
        new(false, Error: PasswordAuthConstants.InvalidCredentialsError, Message: PasswordAuthConstants.InvalidCredentialsMessage);
}
