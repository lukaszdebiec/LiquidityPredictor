using System.Text.Json.Serialization;
using LiquidityPredictor.Models;

namespace LiquidityPredictor.Json;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    WriteIndented = false)]
[JsonSerializable(typeof(FredResponse))]
[JsonSerializable(typeof(DtsResponse))]
[JsonSerializable(typeof(FiscalAuctionsResponse))]
[JsonSerializable(typeof(List<TreasuryDirectRecord>))]
[JsonSerializable(typeof(TelegramResponse))]
[JsonSerializable(typeof(PipelineSummary))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(HealthResponse))]
public sealed partial class AppJsonContext : JsonSerializerContext
{
}
