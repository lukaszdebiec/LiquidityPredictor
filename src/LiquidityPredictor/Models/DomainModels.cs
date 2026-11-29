using System.Text.Json.Serialization;

namespace LiquidityPredictor.Models;

// ============================================================================
// External API DTOs (System.Text.Json Source-Generator friendly)
// ============================================================================

public sealed class FredResponse
{
    [JsonPropertyName("observations")]
    public List<FredObservation>? Observations { get; set; }
}

public sealed class FredObservation
{
    [JsonPropertyName("date")]
    public string? Date { get; set; }

    [JsonPropertyName("value")]
    public string? Value { get; set; }
}

public sealed class FiscalMeta
{
    [JsonPropertyName("total-pages")]
    public int TotalPages { get; set; } = 1;
}

public sealed class DtsResponse
{
    [JsonPropertyName("data")]
    public List<DtsRecord>? Data { get; set; }

    [JsonPropertyName("meta")]
    public FiscalMeta? Meta { get; set; }
}

public sealed class DtsRecord
{
    [JsonPropertyName("record_date")]
    public string? RecordDate { get; set; }

    [JsonPropertyName("account_type")]
    public string? AccountType { get; set; }

    [JsonPropertyName("open_today_bal")]
    public string? OpenTodayBal { get; set; }

    [JsonPropertyName("close_today_bal")]
    public string? CloseTodayBal { get; set; }
}

public sealed class FiscalAuctionsResponse
{
    [JsonPropertyName("data")]
    public List<FiscalAuctionRecord>? Data { get; set; }

    [JsonPropertyName("meta")]
    public FiscalMeta? Meta { get; set; }
}

public sealed class FiscalAuctionRecord
{
    [JsonPropertyName("cusip")]
    public string? Cusip { get; set; }

    [JsonPropertyName("security_type")]
    public string? SecurityType { get; set; }

    [JsonPropertyName("security_term")]
    public string? SecurityTerm { get; set; }

    [JsonPropertyName("issue_date")]
    public string? IssueDate { get; set; }

    [JsonPropertyName("maturity_date")]
    public string? MaturityDate { get; set; }

    [JsonPropertyName("offering_amt")]
    public string? OfferingAmt { get; set; }

    [JsonPropertyName("total_accepted")]
    public string? TotalAccepted { get; set; }

    [JsonPropertyName("soma_accepted")]
    public string? SomaAccepted { get; set; }

    [JsonPropertyName("reopening")]
    public string? Reopening { get; set; }
}

public sealed class TreasuryDirectRecord
{
    [JsonPropertyName("cusip")]
    public string? Cusip { get; set; }

    [JsonPropertyName("securityType")]
    public string? SecurityType { get; set; }

    [JsonPropertyName("securityTerm")]
    public string? SecurityTerm { get; set; }

    [JsonPropertyName("issueDate")]
    public string? IssueDate { get; set; }

    [JsonPropertyName("maturityDate")]
    public string? MaturityDate { get; set; }

    [JsonPropertyName("offeringAmount")]
    public string? OfferingAmount { get; set; }

    [JsonPropertyName("totalAccepted")]
    public string? TotalAccepted { get; set; }

    [JsonPropertyName("somaAccepted")]
    public string? SomaAccepted { get; set; }

    [JsonPropertyName("reopening")]
    public string? Reopening { get; set; }
}

public sealed class TelegramResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

// ============================================================================
// Domain Models
// ============================================================================

public sealed record TreasuryAuctionEvent(
    string Cusip,
    string SecurityType,
    string SecurityTerm,
    DateOnly? IssueDate,
    DateOnly? MaturityDate,
    double? OfferingAmountB,
    double? TotalAcceptedB,
    double? SomaAcceptedB,
    bool Reopening = false
);

public sealed class FetchedMarketData
{
    public DateOnly AsOfDate { get; init; }
    public Dictionary<string, SortedDictionary<DateOnly, double>> FredSeries { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public SortedDictionary<DateOnly, double> DtsTga { get; init; } = new();
    public List<TreasuryAuctionEvent> UpcomingAuctions { get; init; } = new();
    public List<TreasuryAuctionEvent> AnnouncedAuctions { get; init; } = new();
    public List<TreasuryAuctionEvent> MaturingSecurities { get; init; } = new();
    public List<string> Warnings { get; init; } = new();
}

public sealed record HistoryPoint(
    DateOnly Date,
    double FedB,
    double TgaB,
    double RrpB,
    double UsNlB,
    double? EcbUsdB,
    double? BojUsdB,
    double GlpB,
    double? Sp500
);

public sealed record ForecastPoint(
    DateOnly Date,
    double GlpB,
    double GlpLowerB,
    double GlpUpperB,
    double TgaB,
    double RrpB,
    double NetIssuanceB,
    double LiquidityImpactTgaB,
    double LiquidityImpactCbRrpB,
    double LiquidityImpactCycleB
);

public sealed record LiquidityMetrics(
    DateOnly AsOfDate,
    string Mode,
    string Regime,
    double GlpCurrentB,
    double GlpChange7dB,
    double GlpChange7dPct,
    double GlpChange30dB,
    double GlpChange30dPct,
    double GlpForecast30dB,
    double GlpForecast30dDeltaB,
    double GlpForecast30dDeltaPct,
    double GlpForecast45dB,
    double GlpForecast45dDeltaB,
    double GlpForecast45dDeltaPct,
    double UsNlCurrentB,
    double UsNlChange7dB,
    double UsNlChange30dB,
    double FedCurrentB,
    double TgaCurrentB,
    double RrpCurrentB,
    double? EcbUsdCurrentB,
    double? BojUsdCurrentB,
    double? Sp500Current,
    double? Sp500Change30dPct,
    string DivergenceSignal,
    double NetIssuance14dB,
    double QraTgaTargetB,
    string QraTgaMode,
    Dictionary<string, int> SeriesLagsDays,
    List<string> Warnings
);

public sealed record LiquidityModelResult(
    List<HistoryPoint> History,
    List<ForecastPoint> Forecast,
    LiquidityMetrics Metrics
);

// ============================================================================
// HTTP Endpoint Responses
// ============================================================================

public sealed record PipelineSummary(
    string Status,
    string AsOfDate,
    string Mode,
    string Regime,
    double GlpCurrentB,
    double UsNlCurrentB,
    double GlpForecast30dDeltaB,
    double GlpForecast45dDeltaB,
    double QraTgaTargetB,
    string QraTgaMode,
    bool DryRun,
    int ChartBytes,
    double ElapsedSec,
    List<string> Warnings
);

public sealed record ErrorResponse(string Status, string Error);

public sealed record HealthResponse(string Status, string Runtime);
