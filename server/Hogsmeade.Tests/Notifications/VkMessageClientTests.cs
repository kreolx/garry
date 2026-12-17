using System.Net;
using Hogsmeade.Server.Modules.Notifications;
using Hogsmeade.Tests.Auth;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Notifications;

public sealed class VkMessageClientTests
{
    private const string TestAccessToken = "vk-test-access-token-9f8e7d6c5b4a";
    private const string SecretErrorMarker = "secret-marker-msg";
    private const long TestPeerId = 2_000_000_001;

    [Fact]
    public async Task SendMessageAsync_ConfiguredClient_PostsFormUrlEncodedAndReturnsMessageId()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"response": 321}""");
        var client = CreateClient(handler);
        const string text = "Привет, Хогсмид! Код: 42 + 7 = 49";

        var messageId = await client.SendMessageAsync(text, 987_654, CancellationToken.None);

        Assert.Equal(321L, messageId);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.vk.ru/method/messages.send", request.Uri!.ToString());
        Assert.StartsWith("application/x-www-form-urlencoded", request.ContentType, StringComparison.OrdinalIgnoreCase);

        var fields = ParseForm(request.Body);
        Assert.Equal(TestAccessToken, fields["access_token"]);
        Assert.Equal("5.199", fields["v"]);
        Assert.Equal(TestPeerId.ToString(), fields["peer_id"]);
        Assert.Equal("987654", fields["random_id"]);
        Assert.Equal(text, fields["message"]);
        Assert.False(fields.ContainsKey("group_id"));
    }

    [Fact]
    public async Task SendMessageAsync_WithGroupId_CustomBaseUrlAndApiVersion_UsesConfiguredValues()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"response": 654}""");
        var client = CreateClient(handler, options =>
        {
            options.BaseUrl = "https://vk-gateway.example.com/custom/method/";
            options.ApiVersion = "5.131";
            options.GroupId = 777;
        });

        var messageId = await client.SendMessageAsync("Тест", 42, CancellationToken.None);

        Assert.Equal(654L, messageId);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://vk-gateway.example.com/custom/method/messages.send", request.Uri!.ToString());
        Assert.DoesNotContain("//messages.send", request.Uri.ToString(), StringComparison.Ordinal);

        var fields = ParseForm(request.Body);
        Assert.Equal("777", fields["group_id"]);
        Assert.Equal("5.131", fields["v"]);
        Assert.Equal(TestAccessToken, fields["access_token"]);
        Assert.Equal("Тест", fields["message"]);
    }

    [Fact]
    public async Task SendMessageAsync_TrailingSlashDefaultBaseUrl_UsesCanonicalEndpoint()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"response": 1}""");
        var client = CreateClient(handler, options => options.BaseUrl = "https://api.vk.ru/method/");

        await client.SendMessageAsync("Тест", 1, CancellationToken.None);

        Assert.Equal("https://api.vk.ru/method/messages.send", Assert.Single(handler.Requests).Uri!.ToString());
    }

    [Fact]
    public async Task SendMessageAsync_TrimsWhitespaceAroundMessage()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"response": 11}""");
        var client = CreateClient(handler);

        await client.SendMessageAsync("  \n Привет, мир! \t  ", 5, CancellationToken.None);

        var fields = ParseForm(Assert.Single(handler.Requests).Body);
        Assert.Equal("Привет, мир!", fields["message"]);
    }

    [Fact]
    public async Task SendMessageAsync_MessageLongerThan9000Chars_TruncatesTo9000Chars()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"response": 12}""");
        var client = CreateClient(handler);
        var longText = "  " + new string('а', 9_001) + "  ";

        await client.SendMessageAsync(longText, 6, CancellationToken.None);

        var fields = ParseForm(Assert.Single(handler.Requests).Body);
        Assert.Equal(9_000, fields["message"].Length);
        Assert.Equal(new string('а', 9_000), fields["message"]);
    }

    [Theory]
    [InlineData(false, TestAccessToken, TestPeerId)]
    [InlineData(true, "", TestPeerId)]
    [InlineData(true, "   ", TestPeerId)]
    [InlineData(true, null, TestPeerId)]
    [InlineData(true, TestAccessToken, 0)]
    public async Task SendMessageAsync_NotConfigured_ThrowsNotConfiguredWithoutHttpCall(
        bool enabled,
        string? accessToken,
        long peerId)
    {
        var handler = new FakeHttpMessageHandler();
        var client = CreateClient(handler, options =>
        {
            options.Enabled = enabled;
            options.AccessToken = accessToken;
            options.PeerId = peerId;
        });

        var ex = await Assert.ThrowsAsync<VkMessageException>(() =>
            client.SendMessageAsync("Привет", 1, CancellationToken.None));

        Assert.Equal("not_configured", ex.SafeCode);
        Assert.False(ex.IsTransient);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \t\r\n ")]
    public async Task SendMessageAsync_EmptyOrWhitespaceMessage_ThrowsInvalidMessageWithoutHttpCall(string text)
    {
        var handler = new FakeHttpMessageHandler();
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<VkMessageException>(() =>
            client.SendMessageAsync(text, 1, CancellationToken.None));

        Assert.Equal("invalid_message", ex.SafeCode);
        Assert.False(ex.IsTransient);
        Assert.Empty(handler.Requests);
    }

    public static IEnumerable<object[]> ProviderFailureResponses()
    {
        yield return new object[]
        {
            HttpStatusCode.InternalServerError,
            """{"error":{"error_code":10,"error_msg":"secret-marker-msg"}}""",
            "provider_error",
            true,
        };
        yield return new object[]
        {
            HttpStatusCode.BadRequest,
            """{"error":{"error_code":5,"error_msg":"secret-marker-msg"}}""",
            "provider_error",
            false,
        };
        yield return new object[]
        {
            HttpStatusCode.TooManyRequests,
            """{"error":{"error_code":6,"error_msg":"secret-marker-msg"}}""",
            "provider_error",
            true,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            """{"error":{"error_code":901,"error_msg":"secret-marker-msg","request_params":[]}}""",
            "vk_error_901",
            false,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            """{"error":{"error_code":6,"error_msg":"secret-marker-msg"}}""",
            "vk_error_6",
            true,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            """{"error":{"error_code":1,"error_msg":"secret-marker-msg"}}""",
            "vk_error_1",
            true,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            """{"error":{"error_code":10,"error_msg":"secret-marker-msg"}}""",
            "vk_error_10",
            true,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            "not-json{ secret-marker-msg",
            "provider_unavailable",
            true,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            """{"response":{}}""",
            "provider_error",
            false,
        };
        yield return new object[]
        {
            HttpStatusCode.OK,
            """{"unexpected":"secret-marker-msg"}""",
            "provider_error",
            false,
        };
    }

    [Theory]
    [MemberData(nameof(ProviderFailureResponses))]
    public async Task SendMessageAsync_ProviderFailures_ThrowVkMessageExceptionWithoutLeakingSecrets(
        HttpStatusCode statusCode,
        string responseBody,
        string expectedSafeCode,
        bool expectedIsTransient)
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson(responseBody, statusCode);
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<VkMessageException>(() =>
            client.SendMessageAsync("Привет", 42, CancellationToken.None));

        Assert.Equal(expectedSafeCode, ex.SafeCode);
        Assert.Equal(expectedIsTransient, ex.IsTransient);
        Assert.DoesNotContain(TestAccessToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccessToken, ex.SafeCode, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretErrorMarker, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretErrorMarker, ex.SafeCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendMessageAsync_HttpRequestException_ThrowsProviderUnavailableWithoutLeakingSecrets()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue((_, _) => throw new HttpRequestException("boom"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<VkMessageException>(() =>
            client.SendMessageAsync("Привет", 42, CancellationToken.None));

        Assert.Equal("provider_unavailable", ex.SafeCode);
        Assert.True(ex.IsTransient);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain(TestAccessToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccessToken, ex.SafeCode, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretErrorMarker, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretErrorMarker, ex.SafeCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendMessageAsync_HttpTimeout_ThrowsProviderUnavailable()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue((_, _) => throw new TaskCanceledException("timed out"));
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<VkMessageException>(() =>
            client.SendMessageAsync("Привет", 42, CancellationToken.None));

        Assert.Equal("provider_unavailable", ex.SafeCode);
        Assert.True(ex.IsTransient);
        Assert.DoesNotContain(TestAccessToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccessToken, ex.SafeCode, StringComparison.Ordinal);
    }

    private static VkMessageClient CreateClient(FakeHttpMessageHandler handler, Action<VkNotifyOptions>? configure = null)
    {
        var options = new VkNotifyOptions
        {
            Enabled = true,
            AccessToken = TestAccessToken,
            PeerId = TestPeerId,
        };
        configure?.Invoke(options);
        return new VkMessageClient(new HttpClient(handler), Options.Create(options));
    }

    private static Dictionary<string, string> ParseForm(string? body)
    {
        Assert.NotNull(body);
        return body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(
                pair => UrlDecode(pair[0]),
                pair => UrlDecode(pair.Length > 1 ? pair[1] : string.Empty),
                StringComparer.Ordinal);
    }

    private static string UrlDecode(string value) =>
        Uri.UnescapeDataString(value.Replace("+", " ", StringComparison.Ordinal));
}
