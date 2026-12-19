using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Hogsmeade.Server.Modules.Auth;

public interface IAuthModule;

public static class AuthModule
{
    public const string SessionCookieName = "hogsmeade_session";
    public const string VkUserIdClaim = "vk_user_id";
    public const string VkAppIdClaim = "vk_app_id";
    public const string ProviderClaim = "provider";

    public static IServiceCollection AddAuthModule(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddSingleton<IAuthModule, AuthModuleMarker>();
        services.TryAddSingleton(TimeProvider.System);

        var dataProtection = services.AddDataProtection()
            .SetApplicationName("Hogsmeade");

        var keysPath = configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            var resolvedKeysPath = Path.IsPathRooted(keysPath)
                ? keysPath
                : Path.Combine(environment.ContentRootPath, keysPath);
            Directory.CreateDirectory(resolvedKeysPath);
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(resolvedKeysPath));
        }
        else if (configuration.GetValue("DataProtection:UseRedis", false))
        {
            var redisKey = configuration["DataProtection:RedisKey"];
            if (string.IsNullOrWhiteSpace(redisKey))
            {
                redisKey = "hogsmeade:dataprotection:keys";
            }

            services.AddOptions<KeyManagementOptions>()
                .Configure<IConnectionMultiplexer>((options, multiplexer) =>
                {
                    options.XmlRepository = new RedisXmlRepository(multiplexer, redisKey);
                });
        }

        services.Configure<VkIdOptions>(configuration.GetSection("VkId"));
        services.Configure<YandexIdOptions>(configuration.GetSection("YandexId"));
        services.Configure<VkMiniAppOptions>(configuration.GetSection("VkMiniApp"));
        services.Configure<PhoneAuthOptions>(configuration.GetSection("PhoneAuth"));
        services.Configure<PasswordAuthOptions>(configuration.GetSection("PasswordAuth"));
        services.Configure<P1SmsOptions>(configuration.GetSection("P1Sms"));
        services.Configure<CaptchaOptions>(configuration.GetSection("Captcha"));

        services.TryAddSingleton<InMemoryEconomyDatabase>();
        services.TryAddSingleton<IAccountStore>(sp =>
            EconomyStoreRegistration.IsInMemory(sp.GetService<IConfiguration>())
                ? new InMemoryAccountStore(sp.GetRequiredService<InMemoryEconomyDatabase>())
                : ActivatorUtilities.CreateInstance<EfAccountStore>(sp));

        services.TryAddSingleton<VkIdCorrelationStore>();
        services.TryAddSingleton<VkLaunchParamsVerifier>();
        services.AddHttpClient<VkIdOAuthClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.TryAddSingleton<YandexIdCorrelationStore>();
        services.AddHttpClient<YandexIdOAuthClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        services.TryAddSingleton<ICaptchaService, BuiltInCaptchaService>();
        services.TryAddSingleton<NicknameModerator>();
        services.TryAddSingleton<IPhoneVerificationService, PhoneVerificationService>();
        services.TryAddSingleton<IPasswordAuthService, PasswordAuthService>();
        services.AddHttpClient<IPhoneSmsSender, P1SmsClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        var miniAppEnabled = configuration.GetValue("VkMiniApp:Enabled", false);
        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = SessionCookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = miniAppEnabled ? SameSiteMode.None : SameSiteMode.Lax;
                options.Cookie.SecurePolicy = miniAppEnabled || !environment.IsDevelopment() ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromDays(7);
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnValidatePrincipal = context =>
                {
                    if (IsWebSocketPath(context.HttpContext.Request)
                        && !IsAllowedWebSocketOrigin(context.HttpContext, configuration, environment, miniAppEnabled))
                    {
                        context.RejectPrincipal();
                    }

                    return Task.CompletedTask;
                };
            });

        return services;
    }

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth");

        group.MapGet("/config", (
            IOptions<VkIdOptions> vkIdOptions,
            IOptions<YandexIdOptions> yandexIdOptions,
            IOptions<VkMiniAppOptions> miniAppOptions,
            IOptions<PhoneAuthOptions> phoneOptions,
            IOptions<PasswordAuthOptions> passwordOptions,
            IOptions<P1SmsOptions> p1smsOptions,
            IConfiguration configuration,
            IHostEnvironment environment) =>
        {
            var devAuthEnabled = environment.IsDevelopment() && configuration.GetValue("DevAuth:Enabled", false);
            var phoneAuthEnabled = phoneOptions.Value.IsConfigured(p1smsOptions.Value);
            return Results.Ok(new
            {
                vkIdEnabled = vkIdOptions.Value.IsConfigured(environment),
                yandexIdEnabled = yandexIdOptions.Value.IsConfigured(environment),
                vkMiniAppEnabled = miniAppOptions.Value.IsConfigured,
                devAuthEnabled,
                phoneAuthEnabled,
                captchaRequired = phoneAuthEnabled,
                passwordAuthEnabled = passwordOptions.Value.Enabled,
            });
        }).AllowAnonymous();

        group.MapGet("/vk/login", (
            string? returnTo,
            HttpContext context,
            IOptions<VkIdOptions> vkIdOptions,
            IHostEnvironment environment,
            VkIdCorrelationStore correlationStore,
            VkIdOAuthClient oauthClient) =>
        {
            var options = vkIdOptions.Value;
            if (!options.IsConfigured(environment))
            {
                return Results.NotFound();
            }

            var state = CreateRandomToken();
            var nonce = CreateRandomToken();
            var codeVerifier = CreateRandomToken();
            var codeChallenge = Base64UrlCodec.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

            correlationStore.Issue(context, new VkIdCorrelation(
                state,
                nonce,
                codeVerifier,
                options.RedirectUri!,
                SanitizeReturnTo(returnTo),
                DateTimeOffset.UtcNow));

            return Results.Redirect(oauthClient.BuildAuthorizationUri(state, codeChallenge).ToString());
        }).AllowAnonymous();

        group.MapGet("/vk/callback", async (
            HttpContext context,
            IOptions<VkIdOptions> vkIdOptions,
            IHostEnvironment environment,
            VkIdCorrelationStore correlationStore,
            VkIdOAuthClient oauthClient,
            IAccountStore accountStore,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var options = vkIdOptions.Value;
            if (!options.IsConfigured(environment))
            {
                return Results.NotFound();
            }

            var correlation = correlationStore.ReadAndDelete(context);
            if (correlation is null)
            {
                return Results.Redirect("/?authError=vk_state");
            }

            if (context.Request.Query.ContainsKey("error"))
            {
                return Results.Redirect("/?authError=vk_denied");
            }

            if (!TryReadCallbackParameters(context.Request.Query, out var code, out var state, out var deviceId)
                || string.IsNullOrWhiteSpace(code)
                || string.IsNullOrWhiteSpace(deviceId)
                || !VkIdCorrelationStore.FixedTimeEquals(correlation.State, state))
            {
                return Results.Redirect("/?authError=vk_state");
            }

            try
            {
                var token = await oauthClient.ExchangeCodeAsync(code, correlation.CodeVerifier, deviceId, state!, cancellationToken);
                var profile = await oauthClient.GetUserInfoAsync(token.AccessToken, cancellationToken);
                if (token.UserId is { } tokenUserId && tokenUserId != profile.UserId)
                {
                    return Results.Redirect("/?authError=vk_profile");
                }

                var account = await accountStore.ResolveExternalAccountAsync(
                    "vkid",
                    profile.UserId.ToString(CultureInfo.InvariantCulture),
                    profile.DisplayName,
                    cancellationToken);

                await SignInAsync(context, account.Id, account.DisplayName, "vkid", profile.UserId.ToString(CultureInfo.InvariantCulture), null);
                return Results.Redirect(SanitizeReturnTo(correlation.ReturnTo));
            }
            catch (VkIdOAuthException ex)
            {
                loggerFactory.CreateLogger("Hogsmeade.Server.Modules.Auth.VkId")
                    .LogWarning(
                        "VK ID authentication failed with code {ErrorCode} (diagnostic {DiagnosticCode}).",
                        ex.SafeCode,
                        ex.DiagnosticCode ?? "none");
                return Results.Redirect("/?authError=vk_exchange");
            }
            catch (HttpRequestException ex)
            {
                loggerFactory.CreateLogger("Hogsmeade.Server.Modules.Auth.VkId")
                    .LogWarning(
                        "VK ID authentication failed due to an upstream HTTP error ({ExceptionType}: {ExceptionMessage}).",
                        ex.GetType().Name,
                        ex.Message);
                return Results.Redirect("/?authError=vk_unavailable");
            }
        }).AllowAnonymous();

        group.MapGet("/yandex/login", (
            string? returnTo,
            HttpContext context,
            IOptions<YandexIdOptions> yandexIdOptions,
            IHostEnvironment environment,
            YandexIdCorrelationStore correlationStore,
            YandexIdOAuthClient oauthClient) =>
        {
            var options = yandexIdOptions.Value;
            if (!options.IsConfigured(environment))
            {
                return Results.NotFound();
            }

            var state = CreateRandomToken();
            correlationStore.Issue(context, new YandexIdCorrelation(
                state,
                options.RedirectUri!,
                SanitizeReturnTo(returnTo),
                DateTimeOffset.UtcNow));

            return Results.Redirect(oauthClient.BuildAuthorizationUri(state).ToString());
        }).AllowAnonymous();

        group.MapGet("/yandex/callback", async (
            HttpContext context,
            IOptions<YandexIdOptions> yandexIdOptions,
            IHostEnvironment environment,
            YandexIdCorrelationStore correlationStore,
            YandexIdOAuthClient oauthClient,
            IAccountStore accountStore,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var options = yandexIdOptions.Value;
            if (!options.IsConfigured(environment))
            {
                return Results.NotFound();
            }

            var correlation = correlationStore.ReadAndDelete(context);
            if (correlation is null)
            {
                return Results.Redirect("/?authError=yandex_state");
            }

            if (context.Request.Query.ContainsKey("error"))
            {
                return Results.Redirect("/?authError=yandex_denied");
            }

            if (!TryGetSingleQueryValue(context.Request.Query, "code", out var code)
                || !TryGetSingleQueryValue(context.Request.Query, "state", out var state)
                || string.IsNullOrWhiteSpace(code)
                || string.IsNullOrWhiteSpace(state)
                || !YandexIdCorrelationStore.FixedTimeEquals(correlation.State, state))
            {
                return Results.Redirect("/?authError=yandex_state");
            }

            try
            {
                var token = await oauthClient.ExchangeCodeAsync(code, cancellationToken);
                var profile = await oauthClient.GetUserInfoAsync(token.AccessToken, cancellationToken);
                var displayName = SanitizeYandexDisplayName(profile.Login, profile.DisplayName, profile.UserId);
                var account = await accountStore.ResolveExternalAccountAsync(
                    "yandex",
                    profile.UserId,
                    displayName,
                    cancellationToken);

                await SignInAsync(context, account.Id, account.DisplayName, "yandex", profile.UserId, null);
                return Results.Redirect(SanitizeReturnTo(correlation.ReturnTo));
            }
            catch (YandexIdOAuthException ex)
            {
                loggerFactory.CreateLogger("Hogsmeade.Server.Modules.Auth.YandexId")
                    .LogWarning(
                        "Yandex ID authentication failed with code {ErrorCode} (diagnostic {DiagnosticCode}).",
                        ex.SafeCode,
                        ex.DiagnosticCode ?? "none");
                return Results.Redirect("/?authError=yandex_exchange");
            }
            catch (HttpRequestException ex)
            {
                loggerFactory.CreateLogger("Hogsmeade.Server.Modules.Auth.YandexId")
                    .LogWarning(
                        "Yandex ID authentication failed due to an upstream HTTP error ({ExceptionType}: {ExceptionMessage}).",
                        ex.GetType().Name,
                        ex.Message);
                return Results.Redirect("/?authError=yandex_unavailable");
            }
        }).AllowAnonymous();

        group.MapPost("/vk-mini-app/session", async (
            VkMiniAppSessionRequest request,
            HttpContext context,
            IOptions<VkMiniAppOptions> miniAppOptions,
            VkLaunchParamsVerifier launchParamsVerifier,
            IAccountStore accountStore,
            CancellationToken cancellationToken) =>
        {
            var options = miniAppOptions.Value;
            if (!options.IsConfigured)
            {
                return Results.NotFound();
            }

            var verification = launchParamsVerifier.Verify(
                request.LaunchParams,
                options.AppId!,
                options.Secret!,
                TimeSpan.FromHours(Math.Clamp(options.LaunchParamsMaxAgeHours, 1, 168)));
            if (!verification.IsValid || verification.UserId is null)
            {
                return Results.BadRequest(new { error = "invalid_launch_params", message = verification.ErrorMessage });
            }

            var externalId = verification.UserId.Value.ToString(CultureInfo.InvariantCulture);
            var displayName = SanitizeVkMiniAppDisplayName(request.DisplayName);
            var account = await accountStore.ResolveExternalAccountAsync("vk_mini_app", externalId, displayName, cancellationToken);
            await SignInAsync(context, account.Id, account.DisplayName, "vk_mini_app", externalId, verification.AppId?.ToString(CultureInfo.InvariantCulture));

            return Results.Ok(new { accountId = account.Id, displayName = account.DisplayName });
        }).AllowAnonymous();

        group.MapGet("/session", (ClaimsPrincipal user) =>
        {
            if (user.Identity?.IsAuthenticated != true)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(new
            {
                accountId = user.FindFirstValue(ClaimTypes.NameIdentifier),
                displayName = user.Identity.Name,
                provider = user.FindFirstValue(ProviderClaim),
                vkMiniApp = string.Equals(user.FindFirstValue(ProviderClaim), "vk_mini_app", StringComparison.Ordinal),
            });
        });

        group.MapPost("/dev-login", async (
            DevLoginRequest request,
            HttpContext context,
            IConfiguration configuration,
            IHostEnvironment environment,
            IAccountStore accountStore,
            CancellationToken cancellationToken) =>
        {
            var enabled = configuration.GetValue("DevAuth:Enabled", false);
            if (!enabled || !environment.IsDevelopment())
            {
                return Results.NotFound();
            }

            var displayName = SanitizeDevDisplayName(request.DisplayName);
            var externalId = displayName.ToUpperInvariant();
            var account = await accountStore.ResolveExternalAccountAsync("dev", externalId, displayName, cancellationToken);

            await SignInAsync(context, account.Id, account.DisplayName, "dev", null, null);
            return Results.Ok(new { accountId = account.Id, displayName = account.DisplayName });
        }).AllowAnonymous();

        group.MapPost("/password/login", async (
            PasswordLoginRequest request,
            HttpContext context,
            IOptions<PasswordAuthOptions> passwordOptions,
            IPasswordAuthService passwordAuthService,
            CancellationToken cancellationToken) =>
        {
            if (!passwordOptions.Value.Enabled)
            {
                return Results.NotFound();
            }

            var result = await passwordAuthService.LoginAsync(request.Login, request.Password, cancellationToken);
            if (!result.Success || result.Account is null)
            {
                return Results.Json(
                    new
                    {
                        error = result.Error ?? PasswordAuthConstants.InvalidCredentialsError,
                        message = result.Message ?? PasswordAuthConstants.InvalidCredentialsMessage,
                    },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            var account = result.Account;
            await SignInAsync(context, account.Id, account.DisplayName, PasswordAuthConstants.ProviderName, null, null);
            return Results.Ok(new { accountId = account.Id, displayName = account.DisplayName });
        }).AllowAnonymous();

        group.MapPost("/logout", async (
            HttpContext context,
            IConfiguration configuration,
            IHostEnvironment environment,
            IOptions<VkMiniAppOptions> miniAppOptions) =>
        {
            if (!IsAllowedStateChangingOrigin(context, configuration, environment, miniAppOptions.Value.IsConfigured))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).AllowAnonymous();

        group.MapGet("/phone/captcha", (
            IOptions<PhoneAuthOptions> phoneOptions,
            IOptions<P1SmsOptions> p1smsOptions,
            ICaptchaService captcha) =>
        {
            if (!phoneOptions.Value.IsConfigured(p1smsOptions.Value))
            {
                return Results.NotFound();
            }

            return Results.Ok(captcha.Issue());
        }).AllowAnonymous();

        group.MapPost("/phone/send-code", async (
            PhoneSendCodeRequest request,
            HttpContext context,
            IOptions<PhoneAuthOptions> phoneOptions,
            IOptions<P1SmsOptions> p1smsOptions,
            IPhoneVerificationService phoneVerification,
            CancellationToken cancellationToken) =>
        {
            if (!phoneOptions.Value.IsConfigured(p1smsOptions.Value))
            {
                return Results.NotFound();
            }

            var remoteIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var result = await phoneVerification.SendCodeAsync(
                request.Phone,
                request.CaptchaId,
                request.CaptchaAnswer,
                remoteIp,
                cancellationToken);

            if (result.Success)
            {
                return Results.Ok(new
                {
                    success = true,
                    result.ExpiresInSeconds,
                    result.ResendAfterSeconds,
                });
            }

            return result.Error switch
            {
                PhoneAuthError.InvalidPhone => Results.BadRequest(new { error = "invalid_phone", result.Message }),
                PhoneAuthError.InvalidCaptcha => Results.BadRequest(new { error = "invalid_captcha", result.Message }),
                PhoneAuthError.RateLimited => RateLimited(context, "sms_rate_limited", result.Message, result.RetryAfterSeconds),
                PhoneAuthError.ProviderUnavailable => Results.Json(
                    new { error = "sms_unavailable", result.Message },
                    statusCode: StatusCodes.Status502BadGateway),
                _ => Results.BadRequest(new { error = "invalid_phone", result.Message }),
            };
        }).AllowAnonymous();

        group.MapPost("/phone/verify", async (
            PhoneVerifyRequest request,
            HttpContext context,
            IOptions<PhoneAuthOptions> phoneOptions,
            IOptions<P1SmsOptions> p1smsOptions,
            IPhoneVerificationService phoneVerification,
            IAccountStore accountStore,
            CancellationToken cancellationToken) =>
        {
            if (!phoneOptions.Value.IsConfigured(p1smsOptions.Value))
            {
                return Results.NotFound();
            }

            var result = await phoneVerification.VerifyCodeAsync(request.Phone, request.Code, cancellationToken);
            if (result.Success)
            {
                var account = await accountStore.ResolveExternalAccountAsync(
                    "phone",
                    result.NormalizedPhone!,
                    null,
                    cancellationToken);
                await SignInAsync(context, account.Id, account.DisplayName, "phone", null, null);
                return Results.Ok(new { accountId = account.Id, displayName = account.DisplayName });
            }

            return result.Error switch
            {
                PhoneAuthError.InvalidPhone => Results.BadRequest(new { error = "invalid_phone", result.Message }),
                PhoneAuthError.InvalidCode => Results.BadRequest(new { error = "invalid_code", result.Message, result.AttemptsRemaining }),
                PhoneAuthError.CodeExpired => Results.BadRequest(new { error = "code_expired", result.Message }),
                PhoneAuthError.TooManyAttempts => RateLimited(context, "too_many_attempts", result.Message, result.RetryAfterSeconds),
                PhoneAuthError.RateLimited => RateLimited(context, "sms_rate_limited", result.Message, result.RetryAfterSeconds),
                PhoneAuthError.ProviderUnavailable => Results.Json(
                    new { error = "sms_unavailable", result.Message },
                    statusCode: StatusCodes.Status502BadGateway),
                _ => Results.BadRequest(new { error = "invalid_code", result.Message }),
            };
        }).AllowAnonymous();

        group.MapPut("/profile", async (
            HttpContext context,
            NicknameModerator nicknameModerator,
            IAccountStore accountStore,
            CancellationToken cancellationToken) =>
        {
            UpdateProfileRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<UpdateProfileRequest>(cancellationToken);
            }
            catch (Exception ex) when (ex is BadHttpRequestException or JsonException or NotSupportedException)
            {
                return Results.BadRequest(new
                {
                    success = false,
                    error = "invalid_nickname",
                    message = "Некорректное тело запроса.",
                });
            }

            var validation = nicknameModerator.Validate(request?.DisplayName);
            if (!validation.IsValid)
            {
                return Results.BadRequest(new
                {
                    success = false,
                    error = validation.Error,
                    message = validation.Message,
                });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId))
            {
                return Results.Unauthorized();
            }

            var updated = await accountStore.UpdateDisplayNameAsync(accountId, validation.DisplayName!, cancellationToken);
            if (updated is null)
            {
                return Results.Unauthorized();
            }

            var claims = context.User.Claims
                .Where(claim => claim.Type != ClaimTypes.Name)
                .ToList();
            claims.Add(new Claim(ClaimTypes.Name, updated.DisplayName));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);

            return Results.Ok(new { accountId = updated.Id, displayName = updated.DisplayName });
        }).RequireAuthorization();

        return endpoints;
    }

    internal static string SanitizeDevDisplayName(string? displayName)
    {
        var trimmed = displayName?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "DevWizard";
        }

        var collapsed = string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 64 ? collapsed : collapsed[..64];
    }

    internal static string? SanitizeVkMiniAppDisplayName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(displayName.Length, 64));
        var pendingSpace = false;
        for (var i = 0; i < displayName.Length; i++)
        {
            var c = displayName[i];
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (char.IsControl(c))
            {
                continue;
            }

            var charCount = 1;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= displayName.Length || !char.IsLowSurrogate(displayName[i + 1]))
                {
                    continue;
                }

                charCount = 2;
            }
            else if (char.IsLowSurrogate(c))
            {
                continue;
            }

            var spaceCount = pendingSpace ? 1 : 0;
            if (builder.Length + spaceCount + charCount > 64)
            {
                break;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (charCount == 2)
            {
                builder.Append(displayName[++i]);
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    internal static string SanitizeYandexDisplayName(string? login, string? fallbackDisplayName, string userId)
    {
        var normalizedLogin = NormalizeYandexNamePart(login);
        if (normalizedLogin.Length > 0)
        {
            return normalizedLogin;
        }

        var normalizedFallback = NormalizeYandexNamePart(fallbackDisplayName);
        if (normalizedFallback.Length > 0)
        {
            return normalizedFallback;
        }

        var fallback = $"Пользователь Яндекс {userId}";
        return fallback.Length <= 64 ? fallback : fallback[..64];
    }

    private static string NormalizeYandexNamePart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(value.Length, 64));
        var pendingSpace = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (char.IsControl(c) || IsZeroWidthCharacter(c))
            {
                continue;
            }

            var charCount = 1;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    continue;
                }

                charCount = 2;
            }
            else if (char.IsLowSurrogate(c))
            {
                continue;
            }

            var spaceCount = pendingSpace ? 1 : 0;
            if (builder.Length + spaceCount + charCount > 64)
            {
                break;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (charCount == 2)
            {
                builder.Append(value[++i]);
            }
        }

        return builder.ToString();
    }

    private static bool IsZeroWidthCharacter(char c) =>
        c is '\u200B' or '\u200C' or '\u200D' or '\uFEFF' or '\u2060';

    internal static string SanitizeReturnTo(string? returnTo)
    {
        if (string.IsNullOrWhiteSpace(returnTo)
            || returnTo.Length > 256
            || returnTo[0] != '/'
            || returnTo.StartsWith("//", StringComparison.Ordinal)
            || returnTo.StartsWith("/\\", StringComparison.Ordinal)
            || returnTo.Contains('\\')
            || returnTo.Contains('\r')
            || returnTo.Contains('\n'))
        {
            return "/";
        }

        return returnTo;
    }

    private static string CreateRandomToken() => Base64UrlCodec.Encode(RandomNumberGenerator.GetBytes(32));

    private static bool TryReadCallbackParameters(
        IQueryCollection query,
        out string? code,
        out string? state,
        out string? deviceId)
    {
        code = null;
        state = null;
        deviceId = null;
        if (!TryGetSingleQueryValue(query, "code", out code)
            || !TryGetSingleQueryValue(query, "state", out state)
            || !TryGetSingleQueryValue(query, "device_id", out deviceId)
            || !TryGetSingleQueryValue(query, "payload", out var payload))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 4096)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("type", out var typeElement)
                && typeElement.ValueKind == JsonValueKind.String
                && !string.Equals(typeElement.GetString(), "code_v2", StringComparison.Ordinal))
            {
                return false;
            }

            code = root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString()
                : null;
            state = root.TryGetProperty("state", out var stateElement) && stateElement.ValueKind == JsonValueKind.String
                ? stateElement.GetString()
                : null;
            deviceId = root.TryGetProperty("device_id", out var deviceElement) && deviceElement.ValueKind == JsonValueKind.String
                ? deviceElement.GetString()
                : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetSingleQueryValue(IQueryCollection query, string key, out string? value)
    {
        value = null;
        if (!query.TryGetValue(key, out var values))
        {
            return true;
        }

        if (values.Count != 1)
        {
            return false;
        }

        value = values[0];
        return true;
    }

    private static IResult RateLimited(HttpContext context, string error, string? message, int? retryAfterSeconds)
    {
        var retryAfter = Math.Max(1, retryAfterSeconds ?? 1);
        context.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
        return Results.Json(
            new { error, message, retryAfterSeconds = retryAfter },
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    public static Task RefreshSessionDisplayNameAsync(HttpContext context, Guid accountId, string displayName)
    {
        var provider = context.User.FindFirstValue(ProviderClaim) ?? "dev";
        return SignInAsync(
            context,
            accountId,
            displayName,
            provider,
            context.User.FindFirstValue(VkUserIdClaim),
            context.User.FindFirstValue(VkAppIdClaim));
    }

    private static Task SignInAsync(
        HttpContext context,
        Guid accountId,
        string displayName,
        string provider,
        string? vkUserId,
        string? vkAppId)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, accountId.ToString("D")),
            new(ClaimTypes.Name, displayName),
            new(ProviderClaim, provider),
        };
        if (!string.IsNullOrWhiteSpace(vkUserId))
        {
            claims.Add(new Claim(VkUserIdClaim, vkUserId));
        }
        if (!string.IsNullOrWhiteSpace(vkAppId))
        {
            claims.Add(new Claim(VkAppIdClaim, vkAppId));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        return context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
    }

    private static bool IsWebSocketPath(HttpRequest request) =>
        request.Path.Equals("/ws", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedWebSocketOrigin(
        HttpContext context,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool miniAppEnabled) =>
        OriginPolicy.IsAllowedOrigin(context, configuration, environment, miniAppEnabled);

    private static bool IsAllowedStateChangingOrigin(
        HttpContext context,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool miniAppEnabled) =>
        OriginPolicy.IsAllowedStateChangingOrigin(context, configuration, environment, miniAppEnabled);

    private sealed record DevLoginRequest(string? DisplayName);
    private sealed record VkMiniAppSessionRequest(string? LaunchParams, string? DisplayName = null);
    private sealed record PhoneSendCodeRequest(string? Phone, string? CaptchaId, string? CaptchaAnswer);
    private sealed record PhoneVerifyRequest(string? Phone, string? Code);
    private sealed record PasswordLoginRequest(string? Login, string? Password);
    private sealed record UpdateProfileRequest(string? DisplayName);
    private sealed class AuthModuleMarker : IAuthModule;
}
