using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Orofoods.Web.Services.Payments;

public interface IMercadoPagoPointPaymentsSearchClient
{
    Task<MercadoPagoPointPaymentsPage> SearchPageAsync(
        DateTimeOffset beginDate,
        DateTimeOffset endDate,
        int offset,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MercadoPagoPointPaymentSearchRecord>> SearchAllAsync(
        DateTimeOffset beginDate,
        DateTimeOffset endDate,
        CancellationToken cancellationToken = default);
}

public sealed class MercadoPagoPointPaymentsSearchClient(
    HttpClient httpClient,
    IOptions<MercadoPagoPointOptions> credentials,
    IOptions<PointReceivablesOptions> options) : IMercadoPagoPointPaymentsSearchClient
{
    public const int MaximumPageSize = 50;
    public const int MaximumOffset = 10_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<MercadoPagoPointPaymentsPage> SearchPageAsync(
        DateTimeOffset beginDate,
        DateTimeOffset endDate,
        int offset,
        CancellationToken cancellationToken = default)
    {
        if (beginDate > endDate || offset < 0 || offset > MaximumOffset)
            throw new ArgumentOutOfRangeException(nameof(offset), "O intervalo ou offset da consulta Mercado Pago é inválido.");

        if (!IsOfficialApiBaseAddress(httpClient.BaseAddress))
            throw new MercadoPagoPointSearchException("INVALID_API_BASE_ADDRESS");

        var token = credentials.Value.AccessToken;
        if (string.IsNullOrWhiteSpace(token))
            throw new MercadoPagoPointSearchException("CREDENTIAL_NOT_CONFIGURED");

        var pageSize = Math.Clamp(options.Value.RequestPageSize, 1, MaximumPageSize);
        var query = string.Join("&", new Dictionary<string, string>
        {
            ["operation_type"] = "pos_payment",
            ["range"] = "date_last_updated",
            ["begin_date"] = FormatApiDate(beginDate),
            ["end_date"] = FormatApiDate(endDate),
            ["sort"] = "date_last_updated",
            ["criteria"] = "asc",
            ["limit"] = pageSize.ToString(CultureInfo.InvariantCulture),
            ["offset"] = offset.ToString(CultureInfo.InvariantCulture)
        }.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"v1/payments/search?{query}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new MercadoPagoPointSearchException($"HTTP_{(int)response.StatusCode}");

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return ParsePage(document.RootElement);
        }
        catch (JsonException)
        {
            throw new MercadoPagoPointSearchException("INVALID_JSON");
        }
    }

    internal static bool IsOfficialApiBaseAddress(Uri? address) =>
        address is { IsAbsoluteUri: true }
        && string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.Equals(address.Host, "api.mercadopago.com", StringComparison.OrdinalIgnoreCase)
        && address.IsDefaultPort
        && string.IsNullOrEmpty(address.UserInfo)
        && address.AbsolutePath == "/"
        && string.IsNullOrEmpty(address.Query)
        && string.IsNullOrEmpty(address.Fragment);

    public async Task<IReadOnlyList<MercadoPagoPointPaymentSearchRecord>> SearchAllAsync(
        DateTimeOffset beginDate,
        DateTimeOffset endDate,
        CancellationToken cancellationToken = default)
    {
        beginDate = TruncateToMilliseconds(beginDate);
        endDate = TruncateToMilliseconds(endDate);
        var result = new Dictionary<string, MercadoPagoPointPaymentSearchRecord>(StringComparer.Ordinal);
        await SearchWindowAsync(beginDate, endDate, result, cancellationToken);

        return result.Values.ToArray();
    }

    private async Task SearchWindowAsync(
        DateTimeOffset beginDate,
        DateTimeOffset endDate,
        IDictionary<string, MercadoPagoPointPaymentSearchRecord> result,
        CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(options.Value.RequestPageSize, 1, MaximumPageSize);
        var firstPage = await SearchPageAsync(beginDate, endDate, 0, cancellationToken);
        var maximumRows = MaximumOffset + limit;
        if (firstPage.Paging.Total > maximumRows)
        {
            var widthMilliseconds = (endDate.UtcTicks - beginDate.UtcTicks) / TimeSpan.TicksPerMillisecond;
            if (widthMilliseconds < 2)
                throw new MercadoPagoPointSearchException("PAGINATION_RESULT_LIMIT_EXCEEDED_FOR_TIME_SLICE");

            var midpoint = beginDate.AddMilliseconds(widthMilliseconds / 2);
            await SearchWindowAsync(beginDate, midpoint, result, cancellationToken);
            await SearchWindowAsync(midpoint, endDate, result, cancellationToken);
            return;
        }

        var offset = 0;
        var page = firstPage;
        if (page.Paging.Offset != 0)
            throw new MercadoPagoPointSearchException("INVALID_PAGINATION");
        while (true)
        {
            foreach (var payment in page.Results)
            {
                if (!string.IsNullOrWhiteSpace(payment.Id))
                    result[payment.Id] = payment;
            }

            var returnedCount = page.ReturnedCount;
            if (offset + returnedCount >= firstPage.Paging.Total)
                break;
            if (returnedCount == 0)
                throw new MercadoPagoPointSearchException("PAGINATION_INCOMPLETE");

            var nextOffset = offset + returnedCount;
            if (nextOffset > MaximumOffset)
                throw new MercadoPagoPointSearchException("PAGINATION_OFFSET_LIMIT_EXCEEDED");
            offset = nextOffset;
            page = await SearchPageAsync(beginDate, endDate, offset, cancellationToken);
            if (page.Paging.Offset != offset)
                throw new MercadoPagoPointSearchException("INVALID_PAGINATION");
        }
    }

    private static MercadoPagoPointPaymentsPage ParsePage(JsonElement root)
    {
        var envelope = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray().FirstOrDefault()
            : root;
        if (envelope.ValueKind != JsonValueKind.Object)
            throw new MercadoPagoPointSearchException("INVALID_RESPONSE_SHAPE");

        if (!envelope.TryGetProperty("paging", out var pagingElement) || pagingElement.ValueKind != JsonValueKind.Object
            || GetInt32(pagingElement, "total") is not { } total
            || GetInt32(pagingElement, "limit") is not { } limit
            || GetInt32(pagingElement, "offset") is not { } offset)
            throw new MercadoPagoPointSearchException("INVALID_PAGINATION");
        var paging = new MercadoPagoPointSearchPaging(total, limit, offset);

        if (!envelope.TryGetProperty("results", out var resultsElement) || resultsElement.ValueKind != JsonValueKind.Array)
            throw new MercadoPagoPointSearchException("INVALID_RESPONSE_SHAPE");

        var items = resultsElement.EnumerateArray().ToArray();
        var results = new List<MercadoPagoPointPaymentSearchRecord>();
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new MercadoPagoPointSearchException("INVALID_PAYMENT_RECORD");
            if (!string.Equals(GetString(item, "operation_type"), "pos_payment", StringComparison.OrdinalIgnoreCase))
                continue;
            results.Add(ParsePayment(item));
        }
        return new MercadoPagoPointPaymentsPage(paging, results, items.Length);
    }

    private static MercadoPagoPointPaymentSearchRecord ParsePayment(JsonElement payment)
    {
        var id = GetString(payment, "id");
        var operationType = GetString(payment, "operation_type");
        var dateCreated = GetDate(payment, "date_created");
        var gross = GetDecimal(payment, "transaction_amount");
        if (string.IsNullOrWhiteSpace(id) || dateCreated is null || gross is null)
            throw new MercadoPagoPointSearchException("INVALID_PAYMENT_RECORD");

        var details = GetObject(payment, "transaction_details");
        var pointInfo = GetObject(payment, "point_of_interaction");
        var pointData = GetObject(pointInfo, "transaction_data");
        var feeAmount = GetFeeAmount(payment);
        var netAmount = GetDecimal(details, "net_received_amount");
        return new MercadoPagoPointPaymentSearchRecord(
            id,
            GetString(payment, "order_id") ?? GetString(GetObject(payment, "order"), "id"),
            GetString(payment, "external_reference"),
            operationType ?? "",
            GetString(payment, "status") ?? "unknown",
            GetString(payment, "status_detail"),
            GetString(payment, "payment_type_id"),
            GetString(payment, "terminal_id") ?? GetString(pointInfo, "terminal_id") ?? GetString(pointData, "terminal_id"),
            GetString(payment, "pos_id") ?? GetString(pointInfo, "pos_id") ?? GetString(pointData, "pos_id"),
            GetString(payment, "store_id") ?? GetString(pointInfo, "store_id") ?? GetString(pointData, "store_id"),
            dateCreated.Value,
            GetDate(payment, "date_approved"),
            GetDate(payment, "date_last_updated"),
            gross.Value,
            feeAmount,
            netAmount,
            GetDecimal(payment, "transaction_amount_refunded") ?? 0m);
    }

    private static decimal? GetFeeAmount(JsonElement payment)
    {
        if (!payment.TryGetProperty("fee_details", out var fees) || fees.ValueKind != JsonValueKind.Array)
            return null;
        var amounts = fees.EnumerateArray().Select(fee => GetDecimal(fee, "amount")).ToArray();
        return amounts.Length == 0 || amounts.Any(amount => amount is null)
            ? null
            : amounts.Sum(amount => amount!.Value);
    }

    private static JsonElement GetObject(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : default;

    private static string? GetString(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static int? GetInt32(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
            ? number
            : null;

    private static decimal? GetDecimal(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;
        return value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number)
            ? number
            : null;
    }

    private static DateTimeOffset? GetDate(JsonElement parent, string name) =>
        DateTimeOffset.TryParse(GetString(parent, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset date)
    {
        var utcTicks = date.UtcTicks - date.UtcTicks % TimeSpan.TicksPerMillisecond;
        return new DateTimeOffset(utcTicks, TimeSpan.Zero);
    }

    private static string FormatApiDate(DateTimeOffset date) => date.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
}

public sealed record MercadoPagoPointPaymentsPage(
    MercadoPagoPointSearchPaging Paging,
    IReadOnlyList<MercadoPagoPointPaymentSearchRecord> Results,
    int ReturnedCount);

public sealed record MercadoPagoPointSearchPaging(int Total, int Limit, int Offset);

public sealed record MercadoPagoPointPaymentSearchRecord(
    string Id,
    string? OrderId,
    string? ExternalReference,
    string OperationType,
    string Status,
    string? StatusDetail,
    string? PaymentType,
    string? TerminalId,
    string? PosId,
    string? StoreId,
    DateTimeOffset DateCreated,
    DateTimeOffset? DateApproved,
    DateTimeOffset? DateLastUpdated,
    decimal GrossAmount,
    decimal? FeeAmount,
    decimal? NetAmount,
    decimal RefundedAmount);

public sealed class MercadoPagoPointSearchException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
