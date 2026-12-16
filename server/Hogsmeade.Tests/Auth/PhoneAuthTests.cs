using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Hogsmeade.Server.Modules.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Auth;

public sealed class PhoneAuthTests
{
    private const string TestApiKey = "test-p1sms-secret-key-9f8e7d6c";
    private const string SvgDataPrefix = "data:image/svg+xml;base64,";
    private static readonly DateTimeOffset InitialTime = DateTimeOffset.Parse("2026-12-16T12:00:00Z");

    [Theory]
    [InlineData("+7 999 123-45-67", "79991234567")]
    [InlineData("8 (999) 123-45-67", "79991234567")]
    [InlineData("9991234567", "79991234567")]
    [InlineData("79991234567", "79991234567")]
    [InlineData("+7 (999) 123-45-67", "79991234567")]
    [InlineData("  8-999-123-45-67  ", "79991234567")]
    [InlineData("+7 999 123 45 67 ext", "79991234567")]
    public void PhoneNumberNormalizer_ValidFormats_ReturnsCanonicalNumber(string input, string expected)
    {
        var ok = PhoneNumberNormalizer.TryNormalize(input, out var normalized);

        Assert.True(ok);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("999123456")]
    [InlineData("899912345678")]
    [InlineData("+1 999 123-45-67")]
    [InlineData("+44 7911 123456")]
    [InlineData("99912345678")]
    [InlineData("+7 099 123-45-67")]
    [InlineData("+7 199 123-45-67")]
    [InlineData("+7 299 123-45-67")]
    [InlineData("8 (299) 123-45-67")]
    public void PhoneNumberNormalizer_InvalidFormats_ReturnsFalse(string? input)
    {
        var ok = PhoneNumberNormalizer.TryNormalize(input, out var normalized);

        Assert.False(ok);
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void BuiltInCaptcha_Issue_ReturnsSvgDataUriAndDefaultExpiry()
    {
        var service = new BuiltInCaptchaService(Options.Create(new CaptchaOptions()), new MutableTimeProvider(InitialTime));

        var challenge = service.Issue();

        Assert.False(string.IsNullOrWhiteSpace(challenge.CaptchaId));
        Assert.Equal(300, challenge.ExpiresInSeconds);
        Assert.StartsWith(SvgDataPrefix, challenge.Image, StringComparison.Ordinal);

        var answer = ExtractCaptchaAnswer(challenge.Image);
        Assert.Equal(5, answer.Length);
        Assert.All(answer, c => Assert.True(c is >= 'A' and <= 'Z' or >= '2' and <= '9'));

        var second = service.Issue();
        Assert.NotEqual(challenge.CaptchaId, second.CaptchaId);
    }

    [Fact]
    public void BuiltInCaptcha_Verify_IsCaseInsensitiveSingleUse_AndRejectsReplay()
    {
        var service = new BuiltInCaptchaService(Options.Create(new CaptchaOptions()), new MutableTimeProvider(InitialTime));
        var challenge = service.Issue();
        var answer = ExtractCaptchaAnswer(challenge.Image);

        Assert.True(service.Verify(challenge.CaptchaId, answer.ToLowerInvariant()));
        Assert.False(service.Verify(challenge.CaptchaId, answer));
        Assert.False(service.Verify(challenge.CaptchaId, answer.ToLowerInvariant()));
    }

    [Fact]
    public void BuiltInCaptcha_Verify_WrongAnswer_ReturnsFalseAndConsumesChallenge()
    {
        var service = new BuiltInCaptchaService(Options.Create(new CaptchaOptions()), new MutableTimeProvider(InitialTime));
        var challenge = service.Issue();
        var answer = ExtractCaptchaAnswer(challenge.Image);
        var wrongAnswer = answer == "AAAAA" ? "BBBBB" : "AAAAA";

        Assert.False(service.Verify(challenge.CaptchaId, wrongAnswer));
        Assert.False(service.Verify(challenge.CaptchaId, answer));
    }

    [Fact]
    public void BuiltInCaptcha_Verify_ExpiredOrUnknownChallenge_ReturnsFalse()
    {
        var time = new MutableTimeProvider(InitialTime);
        var service = new BuiltInCaptchaService(Options.Create(new CaptchaOptions()), time);
        var challenge = service.Issue();
        var answer = ExtractCaptchaAnswer(challenge.Image);

        time.Advance(TimeSpan.FromSeconds(301));

        Assert.False(service.Verify(challenge.CaptchaId, answer));
        Assert.False(service.Verify("unknown-captcha", answer));
        Assert.False(service.Verify(null, answer));
        Assert.False(service.Verify("   ", answer));
    }

    [Fact]
    public async Task P1SmsClient_SendSmsAsync_PostsExpectedJsonPayload()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"status":"success","data":[{"id":1,"status":"sent","phone":"79991234567","message":"x"}]}""");
        var client = CreateP1SmsClient(handler);

        await client.SendSmsAsync("79991234567", "Код входа: 654321", CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://admin.p1sms.ru/apiSms/create", request.Uri!.ToString());
        Assert.StartsWith("application/json", request.ContentType, StringComparison.OrdinalIgnoreCase);

        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(TestApiKey, body.RootElement.GetProperty("apiKey").GetString());
        var sms = Assert.Single(body.RootElement.GetProperty("sms").EnumerateArray());
        Assert.Equal("digit", sms.GetProperty("channel").GetString());
        Assert.Equal("79991234567", sms.GetProperty("phone").GetString());
        Assert.Equal("Код входа: 654321", sms.GetProperty("text").GetString());
    }

    [Fact]
    public async Task P1SmsClient_SendSmsAsync_TrailingSlashBaseUrl_UsesCanonicalEndpoint()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"status":"success","data":[{"id":1,"status":"sent"}]}""");
        var client = CreateP1SmsClient(handler, baseUrl: "https://admin.p1sms.ru/");

        await client.SendSmsAsync("79991234567", "Код: 123456", CancellationToken.None);

        Assert.Equal("https://admin.p1sms.ru/apiSms/create", Assert.Single(handler.Requests).Uri!.ToString());
    }

    public static IEnumerable<object[]> ProviderFailureResponses()
    {
        yield return new object[] { HttpStatusCode.BadRequest, """{"status":"success","data":[{"id":1,"status":"sent"}]}""" };
        yield return new object[] { HttpStatusCode.InternalServerError, """{"status":"error"}""" };
        yield return new object[] { HttpStatusCode.OK, """{"status":"error","data":[{"id":1,"status":"sent"}]}""" };
        yield return new object[] { HttpStatusCode.OK, """{"status":"fail","data":[{"id":1,"status":"sent"}]}""" };
        yield return new object[] { HttpStatusCode.OK, """{"data":[{"id":1,"status":"sent"}]}""" };
        yield return new object[] { HttpStatusCode.OK, """{"status":"success"}""" };
        yield return new object[] { HttpStatusCode.OK, """{"status":"success","data":[]}""" };
        yield return new object[] { HttpStatusCode.OK, "not-json{" };
        yield return new object[] { HttpStatusCode.OK, """{"status":"success","data":[{"id":1,"status":"error","phone":"79991234567"}]}""" };
    }

    [Theory]
    [MemberData(nameof(ProviderFailureResponses))]
    public async Task P1SmsClient_SendSmsAsync_ProviderFailures_ThrowPhoneSmsExceptionWithoutLeakingApiKey(
        HttpStatusCode statusCode,
        string responseBody)
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson(responseBody, statusCode);
        var client = CreateP1SmsClient(handler);

        var ex = await Assert.ThrowsAsync<PhoneSmsException>(() =>
            client.SendSmsAsync("79991234567", "Код: 123456", CancellationToken.None));

        Assert.False(string.IsNullOrWhiteSpace(ex.SafeCode));
        Assert.DoesNotContain(TestApiKey, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestApiKey, ex.SafeCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task P1SmsClient_SendSmsAsync_NotConfigured_ThrowsWithoutHttpCall()
    {
        var handler = new FakeHttpMessageHandler();
        var client = new P1SmsClient(new HttpClient(handler), Options.Create(new P1SmsOptions { ApiKey = "" }));

        var ex = await Assert.ThrowsAsync<PhoneSmsException>(() =>
            client.SendSmsAsync("79991234567", "Код: 123456", CancellationToken.None));

        Assert.Equal("not_configured", ex.SafeCode);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task VerificationService_SendCode_InvalidPhone_ReturnsInvalidPhoneWithoutCaptchaOrSms()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var service = CreateVerificationService(new MutableTimeProvider(InitialTime), captcha, sms);

        var result = await service.SendCodeAsync("12345", "captcha-1", "AB12C", "203.0.113.10");

        Assert.False(result.Success);
        Assert.Equal(PhoneAuthError.InvalidPhone, result.Error);
        Assert.Empty(captcha.VerifyCalls);
        Assert.Empty(sms.Sent);

        var verify = await service.VerifyCodeAsync("12345", "123456");
        Assert.False(verify.Success);
        Assert.Equal(PhoneAuthError.InvalidPhone, verify.Error);
    }

    [Fact]
    public async Task VerificationService_SendCode_FailedCaptcha_ReturnsInvalidCaptchaWithoutSendingSms()
    {
        var captcha = new StubCaptchaService { VerifyResult = false };
        var sms = new RecordingSmsSender();
        var service = CreateVerificationService(new MutableTimeProvider(InitialTime), captcha, sms);

        var result = await service.SendCodeAsync("+7 999 123-45-67", "captcha-1", "wrong", "203.0.113.10");

        Assert.False(result.Success);
        Assert.Equal(PhoneAuthError.InvalidCaptcha, result.Error);
        Assert.Single(captcha.VerifyCalls);
        Assert.Empty(sms.Sent);
    }

    [Fact]
    public async Task VerificationService_HappyPath_DecrementsAttemptsAndRejectsReplayAfterSuccess()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var service = CreateVerificationService(new MutableTimeProvider(InitialTime), captcha, sms);

        var send = await service.SendCodeAsync("+7 999 123-45-67", "captcha-1", "AB12C", "203.0.113.10");

        Assert.True(send.Success);
        Assert.Equal(PhoneAuthError.None, send.Error);
        Assert.Equal(300, send.ExpiresInSeconds);
        Assert.Equal(60, send.ResendAfterSeconds);
        var sent = Assert.Single(sms.Sent);
        Assert.Equal("79991234567", sent.Phone);
        var code = RecordingSmsSender.ExtractCode(sent.Text);

        var wrong = await service.VerifyCodeAsync("8 (999) 123-45-67", DifferentCode(code));
        Assert.False(wrong.Success);
        Assert.Equal(PhoneAuthError.InvalidCode, wrong.Error);
        Assert.Equal(4, wrong.AttemptsRemaining);

        var ok = await service.VerifyCodeAsync("9991234567", code);
        Assert.True(ok.Success);
        Assert.Equal(PhoneAuthError.None, ok.Error);
        Assert.Equal("79991234567", ok.NormalizedPhone);

        var replay = await service.VerifyCodeAsync("79991234567", code);
        Assert.False(replay.Success);
        Assert.Equal(PhoneAuthError.CodeExpired, replay.Error);
    }

    [Fact]
    public async Task VerificationService_ExhaustedAttempts_LocksOutResendUntilCooldownElapses_AndReplacesOldCode()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        var service = CreateVerificationService(time, captcha, sms, options =>
        {
            options.MaxVerifyAttempts = 2;
            options.ResendCooldownSeconds = 60;
        });

        var firstSend = await service.SendCodeAsync("+7 999 123-45-67", "captcha-1", "ok", "203.0.113.10");
        Assert.True(firstSend.Success);
        var oldCode = sms.LastCode;

        var wrong1 = await service.VerifyCodeAsync("79991234567", DifferentCode(oldCode));
        Assert.Equal(PhoneAuthError.InvalidCode, wrong1.Error);
        Assert.Equal(1, wrong1.AttemptsRemaining);

        var wrong2 = await service.VerifyCodeAsync("79991234567", DifferentCode(oldCode));
        Assert.False(wrong2.Success);
        Assert.Equal(PhoneAuthError.TooManyAttempts, wrong2.Error);
        Assert.Equal(60, wrong2.RetryAfterSeconds);

        var lockedSend = await service.SendCodeAsync("79991234567", "captcha-2", "ok", "203.0.113.10");
        Assert.False(lockedSend.Success);
        Assert.Equal(PhoneAuthError.RateLimited, lockedSend.Error);
        Assert.Equal(60, lockedSend.RetryAfterSeconds);
        Assert.Single(sms.Sent);

        time.Advance(TimeSpan.FromSeconds(60));

        var secondSend = await service.SendCodeAsync("79991234567", "captcha-3", "ok", "203.0.113.10");
        Assert.True(secondSend.Success);
        Assert.Equal(2, sms.Sent.Count);
        var newCode = sms.LastCode;

        if (!string.Equals(oldCode, newCode, StringComparison.Ordinal))
        {
            var staleVerify = await service.VerifyCodeAsync("79991234567", oldCode);
            Assert.False(staleVerify.Success);
            Assert.Equal(PhoneAuthError.InvalidCode, staleVerify.Error);
        }

        var verify = await service.VerifyCodeAsync("79991234567", newCode);
        Assert.True(verify.Success);
        Assert.Equal("79991234567", verify.NormalizedPhone);
    }

    [Fact]
    public async Task VerificationService_ResendCooldown_BlocksImmediateResendUntilElapsed()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        var service = CreateVerificationService(time, captcha, sms);

        Assert.True((await service.SendCodeAsync("79991234567", "c1", "ok", "203.0.113.10")).Success);

        var immediate = await service.SendCodeAsync("79991234567", "c2", "ok", "203.0.113.10");
        Assert.False(immediate.Success);
        Assert.Equal(PhoneAuthError.RateLimited, immediate.Error);
        Assert.True(immediate.RetryAfterSeconds > 0);
        Assert.Single(sms.Sent);

        time.Advance(TimeSpan.FromSeconds(30));
        var halfway = await service.SendCodeAsync("79991234567", "c3", "ok", "203.0.113.10");
        Assert.Equal(PhoneAuthError.RateLimited, halfway.Error);
        Assert.Equal(30, halfway.RetryAfterSeconds);

        time.Advance(TimeSpan.FromSeconds(30));
        var afterCooldown = await service.SendCodeAsync("79991234567", "c4", "ok", "203.0.113.10");
        Assert.True(afterCooldown.Success);
        Assert.Equal(2, sms.Sent.Count);
    }

    [Fact]
    public async Task VerificationService_PerPhoneWindowLimit_BlocksAfterMaxCodesUntilWindowElapses()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        var service = CreateVerificationService(time, captcha, sms, options =>
        {
            options.MaxCodesPerPhone = 2;
            options.ResendCooldownSeconds = 0;
            options.RateWindowMinutes = 60;
        });

        Assert.True((await service.SendCodeAsync("79991234567", "c1", "ok", "203.0.113.10")).Success);
        Assert.True((await service.SendCodeAsync("79991234567", "c2", "ok", "203.0.113.10")).Success);

        var limited = await service.SendCodeAsync("79991234567", "c3", "ok", "203.0.113.10");
        Assert.False(limited.Success);
        Assert.Equal(PhoneAuthError.RateLimited, limited.Error);
        Assert.True(limited.RetryAfterSeconds > 0);
        Assert.Equal(2, sms.Sent.Count);

        time.Advance(TimeSpan.FromMinutes(60));
        Assert.True((await service.SendCodeAsync("79991234567", "c4", "ok", "203.0.113.10")).Success);
        Assert.Equal(3, sms.Sent.Count);
    }

    [Fact]
    public async Task VerificationService_PerIpWindowLimit_BlocksSameIpAcrossPhonesButAllowsOtherIp()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var service = CreateVerificationService(new MutableTimeProvider(InitialTime), captcha, sms, options =>
        {
            options.MaxCodesPerIp = 2;
            options.ResendCooldownSeconds = 0;
        });

        Assert.True((await service.SendCodeAsync("79991234567", "c1", "ok", "203.0.113.1")).Success);
        Assert.True((await service.SendCodeAsync("79991234568", "c2", "ok", "203.0.113.1")).Success);

        var limited = await service.SendCodeAsync("79991234569", "c3", "ok", "203.0.113.1");
        Assert.False(limited.Success);
        Assert.Equal(PhoneAuthError.RateLimited, limited.Error);

        Assert.True((await service.SendCodeAsync("79991234569", "c4", "ok", "203.0.113.2")).Success);
        Assert.Equal(3, sms.Sent.Count);
    }

    [Fact]
    public async Task VerificationService_ExpiredCode_ReturnsCodeExpired()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        var service = CreateVerificationService(time, captcha, sms);

        Assert.True((await service.SendCodeAsync("79991234567", "c1", "ok", "203.0.113.10")).Success);
        var code = sms.LastCode;

        time.Advance(TimeSpan.FromSeconds(301));

        var verify = await service.VerifyCodeAsync("79991234567", code);
        Assert.False(verify.Success);
        Assert.Equal(PhoneAuthError.CodeExpired, verify.Error);
    }

    [Fact]
    public async Task VerificationService_ProviderFailure_DoesNotStoreCodeOrConsumeLimits()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender
        {
            Failure = new PhoneSmsException("provider_error", "SMS provider rejected the request."),
        };
        var service = CreateVerificationService(new MutableTimeProvider(InitialTime), captcha, sms, options =>
        {
            options.MaxCodesPerPhone = 1;
            options.MaxCodesPerIp = 1;
            options.ResendCooldownSeconds = 60;
        });

        var failed = await service.SendCodeAsync("79991234567", "c1", "ok", "203.0.113.10");
        Assert.False(failed.Success);
        Assert.Equal(PhoneAuthError.ProviderUnavailable, failed.Error);
        Assert.Single(sms.Sent);

        var verify = await service.VerifyCodeAsync("79991234567", "123456");
        Assert.False(verify.Success);
        Assert.Equal(PhoneAuthError.CodeExpired, verify.Error);

        sms.Failure = new HttpRequestException("upstream down");
        var httpFailed = await service.SendCodeAsync("79991234567", "c2", "ok", "203.0.113.10");
        Assert.False(httpFailed.Success);
        Assert.Equal(PhoneAuthError.ProviderUnavailable, httpFailed.Error);

        sms.Failure = null;
        var recovered = await service.SendCodeAsync("79991234567", "c3", "ok", "203.0.113.10");
        Assert.True(recovered.Success);
        Assert.Equal(3, sms.Sent.Count);

        var ok = await service.VerifyCodeAsync("79991234567", sms.LastCode);
        Assert.True(ok.Success);
    }

    [Fact]
    public async Task VerificationService_NotConfigured_ReturnsProviderUnavailable()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var service = new PhoneVerificationService(
            Options.Create(new PhoneAuthOptions { Enabled = false }),
            Options.Create(new P1SmsOptions { ApiKey = TestApiKey }),
            captcha,
            sms,
            new MutableTimeProvider(InitialTime));

        var result = await service.SendCodeAsync("79991234567", "c1", "ok", "203.0.113.10");

        Assert.False(result.Success);
        Assert.Equal(PhoneAuthError.ProviderUnavailable, result.Error);
        Assert.Empty(captcha.VerifyCalls);
        Assert.Empty(sms.Sent);
    }

    [Fact]
    public async Task Endpoints_DisabledByDefault_ExposeDisabledConfigAndReturn404()
    {
        using var defaultServer = CreateTestServer();
        using var defaultClient = defaultServer.CreateClient();
        await AssertPhoneEndpointsDisabledAsync(defaultClient);

        using var missingKeyServer = CreateTestServer(settings: new Dictionary<string, string?>
        {
            ["PhoneAuth:Enabled"] = "true",
            ["P1Sms:ApiKey"] = "",
        });
        using var missingKeyClient = missingKeyServer.CreateClient();
        await AssertPhoneEndpointsDisabledAsync(missingKeyClient);
    }

    [Fact]
    public async Task Endpoints_Enabled_ConfigAndCaptchaReturn200()
    {
        var captcha = new StubCaptchaService();
        using var server = CreateTestServer(settings: EnabledPhoneSettings(), captcha: captcha, smsSender: new RecordingSmsSender());
        using var client = server.CreateClient();

        var config = await client.GetFromJsonAsync<AuthConfigDto>("/api/auth/config");
        Assert.NotNull(config);
        Assert.True(config.PhoneAuthEnabled);
        Assert.True(config.CaptchaRequired);

        using var captchaResponse = await client.GetAsync("/api/auth/phone/captcha");
        Assert.Equal(HttpStatusCode.OK, captchaResponse.StatusCode);
        var challenge = await captchaResponse.Content.ReadFromJsonAsync<CaptchaChallengeDto>();
        Assert.NotNull(challenge);
        Assert.False(string.IsNullOrWhiteSpace(challenge.CaptchaId));
        Assert.StartsWith(SvgDataPrefix, challenge.Image, StringComparison.Ordinal);
        Assert.Equal(1, captcha.IssueCalls);
    }

    [Fact]
    public async Task Endpoints_SendCode_InvalidPhoneAndInvalidCaptcha_Return400WithoutSendingSms()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        using var server = CreateTestServer(settings: EnabledPhoneSettings(), captcha: captcha, smsSender: sms);
        using var client = server.CreateClient();

        using var invalidPhone = await client.PostAsJsonAsync("/api/auth/phone/send-code", new
        {
            phone = "12345",
            captchaId = "captcha-1",
            captchaAnswer = "ok",
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPhone.StatusCode);
        Assert.Equal("invalid_phone", (await invalidPhone.Content.ReadFromJsonAsync<ErrorDto>())!.Error);

        captcha.VerifyResult = false;
        using var invalidCaptcha = await client.PostAsJsonAsync("/api/auth/phone/send-code", new
        {
            phone = "+7 999 123-45-67",
            captchaId = "captcha-1",
            captchaAnswer = "bad",
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidCaptcha.StatusCode);
        Assert.Equal("invalid_captcha", (await invalidCaptcha.Content.ReadFromJsonAsync<ErrorDto>())!.Error);
        Assert.Empty(sms.Sent);
    }

    [Fact]
    public async Task Endpoints_FullPhoneLoginFlow_IssuesSessionAndReusesAccountOnRepeatLogin()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        using var server = CreateTestServer(settings: EnabledPhoneSettings(), captcha: captcha, smsSender: sms, timeProvider: time);
        using var client = server.CreateClient();

        var challenge = await client.GetFromJsonAsync<CaptchaChallengeDto>("/api/auth/phone/captcha");
        Assert.NotNull(challenge);

        using var sendResponse = await client.PostAsJsonAsync("/api/auth/phone/send-code", new
        {
            phone = "+7 999 123-45-67",
            captchaId = challenge.CaptchaId,
            captchaAnswer = "ok",
        });
        Assert.Equal(HttpStatusCode.OK, sendResponse.StatusCode);
        var sendResult = await sendResponse.Content.ReadFromJsonAsync<SendCodeDto>();
        Assert.NotNull(sendResult);
        Assert.True(sendResult.Success);
        Assert.Equal(300, sendResult.ExpiresInSeconds);
        Assert.Equal(60, sendResult.ResendAfterSeconds);

        var code = sms.LastCode;
        using var wrongVerify = await client.PostAsJsonAsync("/api/auth/phone/verify", new
        {
            phone = "+7 999 123-45-67",
            code = DifferentCode(code),
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongVerify.StatusCode);
        var wrongBody = await wrongVerify.Content.ReadFromJsonAsync<VerifyErrorDto>();
        Assert.Equal("invalid_code", wrongBody!.Error);
        Assert.Equal(4, wrongBody.AttemptsRemaining);

        using var verifyResponse = await client.PostAsJsonAsync("/api/auth/phone/verify", new
        {
            phone = "+7 999 123-45-67",
            code,
        });
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
        var firstCookie = ExtractSessionCookie(verifyResponse);
        var firstAccount = await verifyResponse.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(firstAccount);
        Assert.NotEqual(Guid.Empty, firstAccount.AccountId);
        Assert.Equal("Волшебник", firstAccount.DisplayName);

        var session = await GetSessionAsync(client, firstCookie);
        Assert.Equal(firstAccount.AccountId, session.AccountId);
        Assert.Equal("Волшебник", session.DisplayName);
        Assert.Equal("phone", session.Provider);
        Assert.False(session.VkMiniApp);

        time.Advance(TimeSpan.FromSeconds(60));
        var (secondLogin, _) = await LoginWithPhoneAsync(client, sms, "8 (999) 123-45-67");
        Assert.Equal(firstAccount.AccountId, secondLogin.AccountId);
    }

    [Fact]
    public async Task PhoneSession_RemainsValid_AfterAtLeastEightHours()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        using var server = CreateTestServer(settings: EnabledPhoneSettings(), captcha: captcha, smsSender: sms, timeProvider: time);
        using var client = server.CreateClient();

        var (account, cookie) = await LoginWithPhoneAsync(client, sms, "+7 999 123-45-67");

        var initialSession = await GetSessionAsync(client, cookie);
        Assert.Equal(account.AccountId, initialSession.AccountId);
        Assert.Equal("phone", initialSession.Provider);

        time.Advance(TimeSpan.FromHours(8));

        var sessionAfterEightHours = await GetSessionAsync(client, cookie);
        Assert.Equal(account.AccountId, sessionAfterEightHours.AccountId);
        Assert.Equal(account.DisplayName, sessionAfterEightHours.DisplayName);
        Assert.Equal("phone", sessionAfterEightHours.Provider);
    }

    [Fact]
    public async Task Endpoints_SendCode_CooldownAndProviderFailure_MapTo429And502()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        using var server = CreateTestServer(settings: EnabledPhoneSettings(), captcha: captcha, smsSender: sms);
        using var client = server.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await SendCodeAsync(client, "79991234567")).StatusCode);

        using var cooldown = await SendCodeAsync(client, "79991234567");
        Assert.Equal(HttpStatusCode.TooManyRequests, cooldown.StatusCode);
        Assert.NotNull(cooldown.Headers.RetryAfter);
        var cooldownBody = await cooldown.Content.ReadFromJsonAsync<RateLimitDto>();
        Assert.Equal("sms_rate_limited", cooldownBody!.Error);
        Assert.True(cooldownBody.RetryAfterSeconds > 0);

        sms.Failure = new PhoneSmsException("provider_error", "Provider rejected");
        using var unavailable = await SendCodeAsync(client, "79991234568");
        Assert.Equal(HttpStatusCode.BadGateway, unavailable.StatusCode);
        var unavailableBody = await unavailable.Content.ReadFromJsonAsync<ErrorDto>();
        Assert.Equal("sms_unavailable", unavailableBody!.Error);
        Assert.DoesNotContain(TestApiKey, unavailableBody.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Endpoints_Verify_ExhaustedAttempts_MapsTo429WithRetryAfter()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var settings = EnabledPhoneSettings();
        settings["PhoneAuth:MaxVerifyAttempts"] = "2";
        using var server = CreateTestServer(settings: settings, captcha: captcha, smsSender: sms);
        using var client = server.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await SendCodeAsync(client, "79991234567")).StatusCode);
        var wrongCode = DifferentCode(sms.LastCode);

        using var first = await client.PostAsJsonAsync("/api/auth/phone/verify", new { phone = "79991234567", code = wrongCode });
        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal("invalid_code", (await first.Content.ReadFromJsonAsync<VerifyErrorDto>())!.Error);

        using var second = await client.PostAsJsonAsync("/api/auth/phone/verify", new { phone = "79991234567", code = wrongCode });
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter);
        var body = await second.Content.ReadFromJsonAsync<RateLimitDto>();
        Assert.Equal("too_many_attempts", body!.Error);
        Assert.True(body.RetryAfterSeconds > 0);
    }

    [Fact]
    public async Task Endpoints_Profile_DevLogin_UpdatesNicknameReissuesCookieAndValidatesInput()
    {
        using var server = CreateTestServer("Development", new Dictionary<string, string?>
        {
            ["DevAuth:Enabled"] = "true",
        });
        using var client = server.CreateClient();

        using var anonymous = await client.PutAsJsonAsync("/api/auth/profile", new { displayName = "Новый Ник" });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var login = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "Harry" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginCookie = ExtractSessionCookie(login);
        var account = await login.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(account);

        using var update = await PutProfileAsync(client, loginCookie, "  Новый   Ник ");
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var reissuedCookie = ExtractSessionCookie(update);
        var updated = await update.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(updated);
        Assert.Equal(account.AccountId, updated.AccountId);
        Assert.Equal("Новый Ник", updated.DisplayName);

        var session = await GetSessionAsync(client, reissuedCookie);
        Assert.Equal(account.AccountId, session.AccountId);
        Assert.Equal("Новый Ник", session.DisplayName);
        Assert.Equal("dev", session.Provider);

        using var forbidden = await PutProfileAsync(client, reissuedCookie, "xуй");
        Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        var forbiddenBody = await forbidden.Content.ReadFromJsonAsync<ProfileErrorDto>();
        Assert.False(forbiddenBody!.Success);
        Assert.Equal("forbidden_nickname", forbiddenBody.Error);

        using var blank = await PutProfileAsync(client, reissuedCookie, "   ");
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        var blankBody = await blank.Content.ReadFromJsonAsync<ProfileErrorDto>();
        Assert.False(blankBody!.Success);
        Assert.Equal("invalid_nickname", blankBody.Error);

        Assert.Equal("Новый Ник", (await GetSessionAsync(client, reissuedCookie)).DisplayName);

        using var repeated = await PutProfileAsync(client, reissuedCookie, "Гарри Поттер");
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        var repeatedCookie = ExtractSessionCookie(repeated);
        var repeatedAccount = await repeated.Content.ReadFromJsonAsync<AccountDto>();
        Assert.Equal(account.AccountId, repeatedAccount!.AccountId);
        Assert.Equal("Гарри Поттер", (await GetSessionAsync(client, repeatedCookie)).DisplayName);
    }

    [Fact]
    public async Task Endpoints_Profile_PhoneUser_CanUpdateNicknameAndKeepsAccountId()
    {
        var captcha = new StubCaptchaService();
        var sms = new RecordingSmsSender();
        var time = new MutableTimeProvider(InitialTime);
        using var server = CreateTestServer(settings: EnabledPhoneSettings(), captcha: captcha, smsSender: sms, timeProvider: time);
        using var client = server.CreateClient();

        var (account, cookie) = await LoginWithPhoneAsync(client, sms, "+7 999 123-45-67");

        using var update = await PutProfileAsync(client, cookie, "  Гермиона   Грейнджер ");
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updatedCookie = ExtractSessionCookie(update);
        var updated = await update.Content.ReadFromJsonAsync<AccountDto>();
        Assert.Equal(account.AccountId, updated!.AccountId);
        Assert.Equal("Гермиона Грейнджер", updated.DisplayName);

        var session = await GetSessionAsync(client, updatedCookie);
        Assert.Equal(account.AccountId, session.AccountId);
        Assert.Equal("Гермиона Грейнджер", session.DisplayName);
        Assert.Equal("phone", session.Provider);

        time.Advance(TimeSpan.FromSeconds(60));
        var (relogin, _) = await LoginWithPhoneAsync(client, sms, "9991234567");
        Assert.Equal(account.AccountId, relogin.AccountId);
        Assert.Equal("Гермиона Грейнджер", relogin.DisplayName);
    }

    private static async Task AssertPhoneEndpointsDisabledAsync(HttpClient client)
    {
        var config = await client.GetFromJsonAsync<AuthConfigDto>("/api/auth/config");
        Assert.NotNull(config);
        Assert.False(config.PhoneAuthEnabled);
        Assert.False(config.CaptchaRequired);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/auth/phone/captcha")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/auth/phone/send-code", new
        {
            phone = "+7 999 123-45-67",
            captchaId = "c",
            captchaAnswer = "a",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/auth/phone/verify", new
        {
            phone = "+7 999 123-45-67",
            code = "123456",
        })).StatusCode);
    }

    private static Dictionary<string, string?> EnabledPhoneSettings() => new()
    {
        ["PhoneAuth:Enabled"] = "true",
        ["P1Sms:ApiKey"] = TestApiKey,
    };

    private static TestServer CreateTestServer(
        string environment = "Production",
        Dictionary<string, string?>? settings = null,
        StubCaptchaService? captcha = null,
        RecordingSmsSender? smsSender = null,
        MutableTimeProvider? timeProvider = null)
    {
        var host = new HostBuilder()
            .UseEnvironment(environment)
            .ConfigureAppConfiguration((_, config) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                };
                if (settings is not null)
                {
                    foreach (var (key, value) in settings)
                    {
                        values[key] = value;
                    }
                }

                config.AddInMemoryCollection(values);
            })
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices((context, services) =>
                    {
                        services.AddRouting();
                        services.AddAuthModule(context.Configuration, context.HostingEnvironment);
                        services.AddAuthorization();

                        if (captcha is not null)
                        {
                            services.RemoveAll<ICaptchaService>();
                            services.AddSingleton<ICaptchaService>(captcha);
                        }

                        if (smsSender is not null)
                        {
                            services.RemoveAll<IPhoneSmsSender>();
                            services.AddSingleton<IPhoneSmsSender>(smsSender);
                        }

                        if (timeProvider is not null)
                        {
                            services.RemoveAll<TimeProvider>();
                            services.AddSingleton<TimeProvider>(timeProvider);
                        }
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints => endpoints.MapAuthEndpoints());
                    });
            })
            .Start();

        return host.GetTestServer();
    }

    private static async Task<HttpResponseMessage> SendCodeAsync(HttpClient client, string phone) =>
        await client.PostAsJsonAsync("/api/auth/phone/send-code", new
        {
            phone,
            captchaId = "captcha-1",
            captchaAnswer = "ok",
        });

    private static async Task<(AccountDto Account, string Cookie)> LoginWithPhoneAsync(HttpClient client, RecordingSmsSender sms, string rawPhone)
    {
        Assert.Equal(HttpStatusCode.OK, (await SendCodeAsync(client, rawPhone)).StatusCode);
        using var verify = await client.PostAsJsonAsync("/api/auth/phone/verify", new { phone = rawPhone, code = sms.LastCode });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var cookie = ExtractSessionCookie(verify);
        var account = await verify.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(account);
        return (account, cookie);
    }

    private static async Task<HttpResponseMessage> PutProfileAsync(HttpClient client, string cookie, string displayName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/auth/profile")
        {
            Content = JsonContent.Create(new { displayName }),
        };
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return await client.SendAsync(request);
    }

    private static async Task<SessionDto> GetSessionAsync(HttpClient client, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionDto>();
        Assert.NotNull(session);
        return session;
    }

    private static string ExtractSessionCookie(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie")
            .First(x => x.StartsWith(AuthModule.SessionCookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        return header.Split(';')[0];
    }

    private static string DifferentCode(string code) => code == "000000" ? "111111" : "000000";

    private static string ExtractCaptchaAnswer(string image)
    {
        Assert.StartsWith(SvgDataPrefix, image, StringComparison.Ordinal);
        var svg = Encoding.UTF8.GetString(Convert.FromBase64String(image[SvgDataPrefix.Length..]));
        var document = XDocument.Parse(svg);
        XNamespace ns = "http://www.w3.org/2000/svg";
        var chars = document.Descendants(ns + "text").Select(x => x.Value).ToArray();
        Assert.NotEmpty(chars);
        Assert.All(chars, c => Assert.Equal(1, c.Length));
        return string.Concat(chars);
    }

    private static P1SmsClient CreateP1SmsClient(FakeHttpMessageHandler handler, string baseUrl = "https://admin.p1sms.ru") =>
        new(new HttpClient(handler), Options.Create(new P1SmsOptions
        {
            ApiKey = TestApiKey,
            BaseUrl = baseUrl,
            Channel = "digit",
        }));

    private static PhoneVerificationService CreateVerificationService(
        MutableTimeProvider timeProvider,
        StubCaptchaService captcha,
        RecordingSmsSender smsSender,
        Action<PhoneAuthOptions>? configure = null)
    {
        var options = new PhoneAuthOptions { Enabled = true };
        configure?.Invoke(options);
        return new PhoneVerificationService(
            Options.Create(options),
            Options.Create(new P1SmsOptions { ApiKey = TestApiKey }),
            captcha,
            smsSender,
            timeProvider);
    }

    private sealed record AuthConfigDto(
        bool VkIdEnabled,
        bool VkMiniAppEnabled,
        bool DevAuthEnabled,
        bool PhoneAuthEnabled,
        bool CaptchaRequired);

    private sealed record SendCodeDto(bool Success, int ExpiresInSeconds, int ResendAfterSeconds);
    private sealed record ErrorDto(string Error, string Message);
    private sealed record VerifyErrorDto(string Error, string Message, int? AttemptsRemaining, int? RetryAfterSeconds);
    private sealed record RateLimitDto(string Error, string Message, int RetryAfterSeconds);
    private sealed record ProfileErrorDto(bool Success, string Error, string Message);
    private sealed record AccountDto(Guid AccountId, string DisplayName);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string? Provider, bool VkMiniApp);

    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _utcNow = start;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class StubCaptchaService : ICaptchaService
    {
        public bool VerifyResult { get; set; } = true;
        public int IssueCalls { get; private set; }
        public List<(string? CaptchaId, string? Answer)> VerifyCalls { get; } = [];

        public CaptchaChallengeDto Issue()
        {
            IssueCalls++;
            return new CaptchaChallengeDto($"captcha-{IssueCalls}", SvgDataPrefix + "PHN2Zy8+", 300);
        }

        public bool Verify(string? captchaId, string? answer)
        {
            VerifyCalls.Add((captchaId, answer));
            return VerifyResult;
        }
    }

    private sealed class RecordingSmsSender : IPhoneSmsSender
    {
        public List<(string Phone, string Text)> Sent { get; } = [];
        public Exception? Failure { get; set; }

        public string LastCode => ExtractCode(Sent[^1].Text);

        public Task SendSmsAsync(string normalizedPhone, string text, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Sent.Add((normalizedPhone, text));
            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            return Task.CompletedTask;
        }

        public static string ExtractCode(string text)
        {
            var match = Regex.Match(text, @"(?<!\d)\d{6}(?!\d)");
            Assert.True(match.Success, $"Expected 6-digit OTP in SMS text: {text}");
            return match.Value;
        }
    }
}
