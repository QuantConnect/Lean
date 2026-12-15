namespace QuantConnect.Lean.Platform.Api;
/// <summary>Reports integration state without implying an engine or brokerage is connected.</summary>
public sealed class PlatformOverviewProvider
{
    public PlatformOverview GetOverview() => new(
        EngineStatus: "not-connected",
        ExecutionMode: "paper",
        TradingEnabled: false,
        DataProvider: "not-configured",
        Brokerage: "not-configured",
        AsOfUtc: DateTimeOffset.UtcNow);
}
public sealed record PlatformOverview(
    string EngineStatus, string ExecutionMode, bool TradingEnabled,
    string DataProvider, string Brokerage, DateTimeOffset AsOfUtc);
