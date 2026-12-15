namespace QuantConnect.Lean.Platform.Api.Jobs;

using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using System.Text.Json.Serialization;

public enum JobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

public sealed class JobType
{
    public const string Backtest = "backtest";
}

public sealed class LeanJob
{
    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web);

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Type { get; set; } = JobType.Backtest;
    public string AlgorithmName { get; set; } = string.Empty;
    public string AlgorithmLanguage { get; set; } = "C#";
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal InitialCapital { get; set; } = 100000m;
    public string BrokerageModel { get; set; } = "paper";
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }

    [NotMapped]
    public BacktestResult? Result
    {
        get => string.IsNullOrWhiteSpace(ResultJson)
            ? null
            : JsonSerializer.Deserialize<BacktestResult>(ResultJson, ResultJsonOptions);
        set => ResultJson = value is null ? null : JsonSerializer.Serialize(value, ResultJsonOptions);
    }

    public string? ResultJson { get; set; }
}

public sealed class JobLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid JobId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Level { get; set; } = "Info";
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BacktestResult
{
    [JsonPropertyName("totalReturn")]
    public decimal? TotalReturn { get; set; }
    [JsonPropertyName("annualizedReturn")]
    public decimal? AnnualizedReturn { get; set; }
    [JsonPropertyName("sharpeRatio")]
    public decimal? SharpeRatio { get; set; }
    [JsonPropertyName("sortinoRatio")]
    public decimal? SortinoRatio { get; set; }
    [JsonPropertyName("maxDrawdown")]
    public decimal? MaxDrawdown { get; set; }
    [JsonPropertyName("winRate")]
    public decimal? WinRate { get; set; }
    [JsonPropertyName("profitFactor")]
    public decimal? ProfitFactor { get; set; }
    [JsonPropertyName("equityCurve")]
    public List<EquityPoint> EquityCurve { get; set; } = new();
    [JsonPropertyName("drawdownCurve")]
    public List<EquityPoint> DrawdownCurve { get; set; } = new();
    [JsonPropertyName("trades")]
    public List<TradeSummary> Trades { get; set; } = new();
    [JsonPropertyName("benchmarkComparison")]
    public BenchmarkComparison? BenchmarkComparison { get; set; }
}

public sealed class EquityPoint
{
    [JsonPropertyName("time")]
    public DateTime Time { get; set; }
    [JsonPropertyName("value")]
    public decimal Value { get; set; }
}

public sealed class TradeSummary
{
    [JsonPropertyName("symbol")]
    public string Symbol { get; set; } = string.Empty;
    [JsonPropertyName("direction")]
    public string Direction { get; set; } = string.Empty;
    [JsonPropertyName("quantity")]
    public decimal Quantity { get; set; }
    [JsonPropertyName("price")]
    public decimal Price { get; set; }
    [JsonPropertyName("time")]
    public DateTime Time { get; set; }
    [JsonPropertyName("profitLoss")]
    public decimal ProfitLoss { get; set; }
}

public sealed class BenchmarkComparison
{
    [JsonPropertyName("benchmarkTotalReturn")]
    public decimal? BenchmarkTotalReturn { get; set; }
    [JsonPropertyName("strategyTotalReturn")]
    public decimal? StrategyTotalReturn { get; set; }
    [JsonPropertyName("excessReturn")]
    public decimal? ExcessReturn { get; set; }
}

public sealed class JobExecutionResult
{
    public JobStatus Status { get; set; }
    public List<JobLog> Logs { get; set; } = new();
    public BacktestResult? Result { get; set; }
    public string? ErrorMessage { get; set; }
}
