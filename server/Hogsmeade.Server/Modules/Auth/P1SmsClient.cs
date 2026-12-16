using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Auth;

public interface IPhoneSmsSender
{
    Task SendSmsAsync(string normalizedPhone, string text, CancellationToken cancellationToken = default);
}

public sealed class PhoneSmsException(string safeCode, string message) : Exception(message)
{
    public string SafeCode { get; } = safeCode;
}

public sealed class P1SmsClient(HttpClient httpClient, IOptions<P1SmsOptions> options) : IPhoneSmsSender
{
    private readonly P1SmsOptions _options = options.Value;

    public async Task SendSmsAsync(string normalizedPhone, string text, CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            throw new PhoneSmsException("not_configured", "SMS provider is not configured.");
        }

        var endpoint = _options.BaseUrl.TrimEnd('/') + "/apiSms/create";
        var channel = string.IsNullOrWhiteSpace(_options.Channel) ? "digit" : _options.Channel.Trim();
        var payload = JsonSerializer.Serialize(new
        {
            apiKey = _options.ApiKey,
            sms = new[]
            {
                new
                {
                    channel,
                    text,
                    phone = normalizedPhone,
                },
            },
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new PhoneSmsException("provider_error", "SMS provider rejected the request.");
            }

            using var document = await ParseResponseAsync(response, cancellationToken);
            EnsureSuccess(document.RootElement);
        }
        catch (HttpRequestException)
        {
            throw new PhoneSmsException("provider_unavailable", "SMS provider is unavailable.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PhoneSmsException("provider_unavailable", "SMS provider request timed out.");
        }
    }

    private static async Task<JsonDocument> ParseResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new PhoneSmsException("provider_unavailable", "SMS provider returned an invalid response.");
        }
    }

    private static void EnsureSuccess(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("status", out var statusElement)
            || statusElement.ValueKind != JsonValueKind.String
            || !string.Equals(statusElement.GetString(), "success", StringComparison.OrdinalIgnoreCase)
            || !root.TryGetProperty("data", out var dataElement)
            || dataElement.ValueKind != JsonValueKind.Array
            || dataElement.GetArrayLength() == 0)
        {
            throw new PhoneSmsException("provider_error", "SMS provider rejected the request.");
        }

        foreach (var item in dataElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("status", out var itemStatus)
                || itemStatus.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var status = itemStatus.GetString();
            if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "fail", StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase))
            {
                throw new PhoneSmsException("provider_error", "SMS provider rejected the request.");
            }
        }
    }
}
