namespace Orofoods.Web.Services.Payments;

public sealed class PointReceivablesOptions
{
    public const string SectionName = "PointReceivables";

    public bool SyncEnabled { get; set; }
    public int SyncIntervalSeconds { get; set; } = 300;
    public int InitialLookbackDays { get; set; } = 364;
    public int OverlapMinutes { get; set; } = 10;
    public int RequestPageSize { get; set; } = 50;
}
