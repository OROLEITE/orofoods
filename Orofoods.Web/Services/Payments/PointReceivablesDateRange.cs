using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Services.Payments;

public static class PointReceivablesDateRange
{
    private const string IanaTimeZoneId = "America/Sao_Paulo";

    public static TimeZoneInfo SaoPauloTimeZone { get; } = ResolveTimeZone();

    public static PointReceivablesFilter Normalize(PointReceivablesFilter filter, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, SaoPauloTimeZone).DateTime);
        var range = filter.Range?.Trim().ToLowerInvariant();
        if (range == "today")
            return WithDates(filter, today, today);
        if (range == "yesterday")
            return WithDates(filter, today.AddDays(-1), today.AddDays(-1));
        if (range == "last7days")
            return WithDates(filter, today.AddDays(-6), today);
        if (range == "month")
            return WithDates(filter, new DateOnly(today.Year, today.Month, 1), today);

        var from = filter.DateFrom ?? today;
        var to = filter.DateTo ?? today;
        return WithDates(filter, from, to);
    }

    public static (DateTimeOffset StartUtc, DateTimeOffset EndExclusiveUtc) ToUtcBounds(DateOnly dateFrom, DateOnly dateTo)
    {
        var localStart = dateFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var localEndExclusive = dateTo.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var start = new DateTimeOffset(localStart, SaoPauloTimeZone.GetUtcOffset(localStart));
        var end = new DateTimeOffset(localEndExclusive, SaoPauloTimeZone.GetUtcOffset(localEndExclusive));
        return (start.ToUniversalTime(), end.ToUniversalTime());
    }

    public static DateTimeOffset ToSaoPaulo(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, SaoPauloTimeZone);

    private static PointReceivablesFilter WithDates(PointReceivablesFilter source, DateOnly from, DateOnly to) => new()
    {
        DateFrom = from,
        DateTo = to,
        DriverId = source.DriverId,
        WmcDriverCode = source.WmcDriverCode?.Trim(),
        Romaneio = source.Romaneio?.Trim(),
        Status = source.Status?.Trim(),
        AssociationResult = source.AssociationResult,
        Range = source.Range
    };

    private static TimeZoneInfo ResolveTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(IanaTimeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
        }
    }
}
