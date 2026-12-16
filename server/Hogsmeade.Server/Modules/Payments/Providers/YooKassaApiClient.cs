using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed record YooKassaPaymentInfo(
    string Id,
    string Status,
    bool Paid,
    long AmountMinorUnits,
    string Currency,
    Guid? OrderId,
    bool IsTestMode);

public sealed record YooKassaRefundInfo(
    string Id,
    string Status,
    string PaymentId,
    long AmountMinorUnits,
    string Currency);

public interface IYooKassaApiClient
{
    Task<ProviderCreateOrderResult> CreatePaymentAsync(PaymentOrder order, PaymentPackageDto package, CancellationToken cancellationToken);

    Task<YooKassaPaymentInfo?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken);

    Task<YooKassaRefundInfo?> GetRefundAsync(string refundId, CancellationToken cancellationToken);
}

public sealed class YooKassaApiClient(
    HttpClient httpClient,
    IOptions<YooKassaOptions> options,
    ILogger<YooKassaApiClient>? logger = null) : IYooKassaApiClient
{
    private const int MaxErrorBodyBytes = 16 * 1024;
    private const string NetworkErrorMessage = "Не удалось связаться с API ЮKassa. Проверьте доступ сервера в интернет и повторите попытку позже.";
    private const string InvalidResponseMessage = "ЮKassa вернула некорректный ответ при создании платежа.";
    private const string AuthErrorMessage = "ЮKassa отклонила авторизацию. Проверьте YooKassa:ShopId и YooKassa:SecretKey.";
    private const string RateLimitErrorMessage = "ЮKassa ограничила частоту запросов. Повторите попытку позже.";
    private const string UnavailableErrorMessage = "API ЮKassa временно недоступно. Повторите попытку позже.";
    private readonly YooKassaOptions _options = options.Value;

    public async Task<ProviderCreateOrderResult> CreatePaymentAsync(
        PaymentOrder order,
        PaymentPackageDto package,
        CancellationToken cancellationToken)
    {
        if (!_options.HasOfficialConfiguration)
        {
            return new ProviderCreateOrderResult(PaymentProviderStatus.NotConfigured, Message: YooKassaPaymentProvider.NotConfiguredMessage);
        }

        if (order.Id == Guid.Empty || package.AmountMinorUnits <= 0 || !IsValidCurrency(package.Currency))
        {
            return new ProviderCreateOrderResult(PaymentProviderStatus.InvalidRequest, Message: "Некорректные параметры заказа для оплаты через ЮKassa.");
        }

        var payload = JsonSerializer.Serialize(new
        {
            amount = new
            {
                value = FormatAmount(package.AmountMinorUnits),
                currency = package.Currency,
            },
            capture = true,
            confirmation = new
            {
                type = "redirect",
                return_url = _options.ReturnUrl,
            },
            description = package.Title,
            metadata = new
            {
                order_id = order.Id.ToString("D"),
            },
        });

        using var request = CreateRequest(HttpMethod.Post, BuildEndpoint("payments"));
        request.Headers.TryAddWithoutValidation("Idempotence-Key", order.Id.ToString("N"));
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger?.LogWarning(ex, "YooKassa create payment request failed due to a network or timeout error.");
            return new ProviderCreateOrderResult(PaymentProviderStatus.InvalidRequest, Message: NetworkErrorMessage);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                return await CreateErrorResultAsync(response, cancellationToken);
            }

            try
            {
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !TryGetRequiredString(root, "id", out var paymentId)
                    || !IsValidObjectId(paymentId)
                    || !TryGetConfirmationUrl(root, out var confirmationUrl))
                {
                    logger?.LogWarning("YooKassa create payment response is missing required fields.");
                    return new ProviderCreateOrderResult(PaymentProviderStatus.InvalidRequest, Message: InvalidResponseMessage);
                }

                return new ProviderCreateOrderResult(PaymentProviderStatus.Available, paymentId, confirmationUrl);
            }
            catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                logger?.LogWarning(ex, "YooKassa create payment response could not be parsed.");
                return new ProviderCreateOrderResult(PaymentProviderStatus.InvalidRequest, Message: InvalidResponseMessage);
            }
        }
    }

    public async Task<YooKassaPaymentInfo?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken)
    {
        if (!_options.HasOfficialConfiguration || !IsValidObjectId(paymentId))
        {
            return null;
        }

        using var request = CreateRequest(HttpMethod.Get, BuildEndpoint($"payments/{Uri.EscapeDataString(paymentId)}"));
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            logger?.LogWarning("YooKassa get payment request failed with HTTP {StatusCode}.", (int)response.StatusCode);
            throw new HttpRequestException($"YooKassa get payment failed with HTTP {(int)response.StatusCode}.");
        }

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return ParsePayment(document.RootElement);
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "YooKassa get payment response was not valid JSON.");
            return null;
        }
    }

    public async Task<YooKassaRefundInfo?> GetRefundAsync(string refundId, CancellationToken cancellationToken)
    {
        if (!_options.HasOfficialConfiguration || !IsValidObjectId(refundId))
        {
            return null;
        }

        using var request = CreateRequest(HttpMethod.Get, BuildEndpoint($"refunds/{Uri.EscapeDataString(refundId)}"));
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            logger?.LogWarning("YooKassa get refund request failed with HTTP {StatusCode}.", (int)response.StatusCode);
            throw new HttpRequestException($"YooKassa get refund failed with HTTP {(int)response.StatusCode}.");
        }

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return ParseRefund(document.RootElement);
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "YooKassa get refund response was not valid JSON.");
            return null;
        }
    }

    internal static bool TryParseAmountMinorUnits(string? value, out long amountMinorUnits)
    {
        amountMinorUnits = 0;
        if (string.IsNullOrEmpty(value) || value.Length > 32)
        {
            return false;
        }

        var span = value.AsSpan();
        var dotIndex = span.IndexOf('.');
        var wholeSpan = dotIndex >= 0 ? span[..dotIndex] : span;
        var fractionSpan = dotIndex >= 0 ? span[(dotIndex + 1)..] : ReadOnlySpan<char>.Empty;
        if (wholeSpan.IsEmpty
            || wholeSpan.Length > 18
            || fractionSpan.Length > 2
            || (dotIndex >= 0 && fractionSpan.IsEmpty))
        {
            return false;
        }

        foreach (var ch in wholeSpan)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        foreach (var ch in fractionSpan)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        if (!long.TryParse(wholeSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var whole))
        {
            return false;
        }

        long fraction = 0;
        if (!fractionSpan.IsEmpty)
        {
            if (!long.TryParse(fractionSpan, NumberStyles.None, CultureInfo.InvariantCulture, out fraction))
            {
                return false;
            }

            if (fractionSpan.Length == 1)
            {
                fraction *= 10;
            }
        }

        try
        {
            amountMinorUnits = checked(whole * 100 + fraction);
        }
        catch (OverflowException)
        {
            return false;
        }

        return amountMinorUnits > 0;
    }

    internal static bool IsValidObjectId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && !value.Any(char.IsControl);

    internal static bool IsValidHttpUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 2048
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsValidCurrency(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 8
        && !value.Any(char.IsControl);

    private static string FormatAmount(long amountMinorUnits) =>
        (amountMinorUnits / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    private Uri BuildEndpoint(string relativePath) =>
        new(new Uri(_options.BaseUrl.TrimEnd('/') + "/"), relativePath);

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri endpoint)
    {
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ShopId}:{_options.SecretKey}"));
        var request = new HttpRequestMessage(method, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<ProviderCreateOrderResult> CreateErrorResultAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;
        var (code, description, parameter) = await ReadErrorDetailsAsync(response.Content, cancellationToken);

        logger?.LogWarning(
            "YooKassa create payment request failed with HTTP {StatusCode} (code={ErrorCode}, parameter={ErrorParameter}): {ErrorDescription}",
            statusCode,
            code,
            parameter,
            description);

        return new ProviderCreateOrderResult(
            PaymentProviderStatus.InvalidRequest,
            Message: BuildCreatePaymentErrorMessage(statusCode, description, parameter));
    }

    private async Task<(string? Code, string? Description, string? Parameter)> ReadErrorDetailsAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        try
        {
            var stream = await content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            while (buffer.Length < MaxErrorBodyBytes)
            {
                var toRead = (int)Math.Min(chunk.Length, MaxErrorBodyBytes - buffer.Length);
                var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                buffer.Write(chunk, 0, read);
            }

            if (buffer.Length == 0)
            {
                return default;
            }

            buffer.Position = 0;
            using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            return (
                ExtractErrorField(root, "code", 64),
                ExtractErrorField(root, "description", 300),
                ExtractErrorField(root, "parameter", 64));
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException or ObjectDisposedException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return default;
        }
    }

    private static string BuildCreatePaymentErrorMessage(int statusCode, string? description, string? parameter) =>
        statusCode switch
        {
            401 or 403 => AuthErrorMessage,
            400 or 422 when !string.IsNullOrEmpty(description) =>
                string.IsNullOrEmpty(parameter)
                    ? $"ЮKassa отклонила платёж: {description}"
                    : $"ЮKassa отклонила платёж: {description} (параметр: {parameter})",
            429 => RateLimitErrorMessage,
            >= 500 => UnavailableErrorMessage,
            _ => $"Не удалось создать платёж в ЮKassa (HTTP {statusCode}).",
        };

    private string? ExtractErrorField(JsonElement root, string propertyName, int maxLength)
    {
        if (!root.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var sanitized = SanitizeErrorText(property.GetString(), maxLength);
        return sanitized.Length == 0 ? null : sanitized;
    }

    private string SanitizeErrorText(string? rawValue, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(rawValue.Length, maxLength));
        var pendingSpace = false;
        for (var i = 0; i < rawValue.Length; i++)
        {
            var c = rawValue[i];
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (char.IsControl(c))
            {
                continue;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= rawValue.Length || !char.IsLowSurrogate(rawValue[i + 1]))
                {
                    continue;
                }

                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(c);
                builder.Append(rawValue[++i]);
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        var sanitized = MaskSecrets(builder.ToString());
        if (sanitized.Length > maxLength)
        {
            var length = maxLength;
            if (char.IsHighSurrogate(sanitized[length - 1]))
            {
                length--;
            }

            sanitized = sanitized[..length];
        }

        return sanitized;
    }

    private string MaskSecrets(string value)
    {
        var masked = value;
        if (!string.IsNullOrEmpty(_options.ShopId) && !string.IsNullOrEmpty(_options.SecretKey))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ShopId}:{_options.SecretKey}"));
            masked = MaskSecret(masked, credentials);
        }

        masked = MaskSecret(masked, _options.SecretKey);
        masked = MaskSecret(masked, _options.ShopId);
        return masked.Replace("Basic", "***", StringComparison.OrdinalIgnoreCase);
    }

    private static string MaskSecret(string value, string? secret) =>
        string.IsNullOrEmpty(secret)
            ? value
            : value.Replace(secret, "***", StringComparison.Ordinal);

    private static YooKassaPaymentInfo? ParsePayment(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !TryGetRequiredString(root, "id", out var id)
            || !IsValidObjectId(id)
            || !TryGetRequiredString(root, "status", out var status)
            || !root.TryGetProperty("paid", out var paidElement)
            || paidElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !TryParseAmountElement(root, out var amountMinorUnits, out var currency))
        {
            return null;
        }

        Guid? orderId = null;
        if (root.TryGetProperty("metadata", out var metadata)
            && metadata.ValueKind == JsonValueKind.Object
            && TryGetRequiredString(metadata, "order_id", out var orderIdRaw)
            && Guid.TryParse(orderIdRaw, out var parsedOrderId)
            && parsedOrderId != Guid.Empty)
        {
            orderId = parsedOrderId;
        }

        var isTestMode = root.TryGetProperty("test", out var testElement)
            && testElement.ValueKind == JsonValueKind.True;

        return new YooKassaPaymentInfo(id, status, paidElement.ValueKind == JsonValueKind.True, amountMinorUnits, currency, orderId, isTestMode);
    }

    private static YooKassaRefundInfo? ParseRefund(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !TryGetRequiredString(root, "id", out var id)
            || !IsValidObjectId(id)
            || !TryGetRequiredString(root, "status", out var status)
            || !TryGetRequiredString(root, "payment_id", out var paymentId)
            || !IsValidObjectId(paymentId)
            || !TryParseAmountElement(root, out var amountMinorUnits, out var currency))
        {
            return null;
        }

        return new YooKassaRefundInfo(id, status, paymentId, amountMinorUnits, currency);
    }

    private static bool TryParseAmountElement(JsonElement root, out long amountMinorUnits, out string currency)
    {
        amountMinorUnits = 0;
        currency = string.Empty;
        if (!root.TryGetProperty("amount", out var amount)
            || amount.ValueKind != JsonValueKind.Object
            || !TryGetRequiredString(amount, "value", out var value)
            || !TryParseAmountMinorUnits(value, out amountMinorUnits)
            || !TryGetRequiredString(amount, "currency", out currency)
            || !IsValidCurrency(currency))
        {
            currency = string.Empty;
            return false;
        }

        return true;
    }

    private static bool TryGetConfirmationUrl(JsonElement root, out string confirmationUrl)
    {
        confirmationUrl = string.Empty;
        if (!root.TryGetProperty("confirmation", out var confirmation)
            || confirmation.ValueKind != JsonValueKind.Object
            || !TryGetRequiredString(confirmation, "confirmation_url", out confirmationUrl)
            || !IsValidHttpUrl(confirmationUrl))
        {
            confirmationUrl = string.Empty;
            return false;
        }

        return true;
    }

    private static bool TryGetRequiredString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            return false;
        }

        value = property.GetString()!;
        return true;
    }
}
