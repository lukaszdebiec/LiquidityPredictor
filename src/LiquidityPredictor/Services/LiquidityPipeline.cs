using System.Diagnostics;
using System.Globalization;
using LiquidityPredictor.Models;

namespace LiquidityPredictor.Services;

public sealed class LiquidityPipeline
{
    private readonly DataFetcher _fetcher;
    private readonly HttpClient _httpClient;
    private readonly ILogger<LiquidityPipeline> _logger;

    public LiquidityPipeline(
        DataFetcher fetcher,
        HttpClient httpClient,
        ILogger<LiquidityPipeline> logger)
    {
        _fetcher = fetcher;
        _httpClient = httpClient;
        _logger = logger;
    }

    public static bool ParseBool(string? value, bool defaultValue = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }
        return value.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";
    }

    public async Task<PipelineSummary> RunAsync(bool? dryRunOverride = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        string fredApiKey = (Environment.GetEnvironmentVariable("FRED_API_KEY") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(fredApiKey))
        {
            throw new InvalidOperationException("Missing required environment variable: FRED_API_KEY");
        }

        bool dryRun = dryRunOverride ?? ParseBool(Environment.GetEnvironmentVariable("DRY_RUN"), false);
        string botToken = (Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN") ?? string.Empty).Trim();
        string chatId = (Environment.GetEnvironmentVariable("TELEGRAM_CHAT_ID") ?? string.Empty).Trim();

        if (!dryRun && (string.IsNullOrEmpty(botToken) || string.IsNullOrEmpty(chatId)))
        {
            throw new InvalidOperationException(
                "Missing required Telegram environment variables: TELEGRAM_BOT_TOKEN and TELEGRAM_CHAT_ID");
        }

        int forecastDays = int.TryParse(Environment.GetEnvironmentVariable("FORECAST_DAYS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fd)
            ? fd
            : 45;
        int lookbackDays = int.TryParse(Environment.GetEnvironmentVariable("CHART_LOOKBACK_DAYS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lb)
            ? lb
            : 180;
        string qraTargetEnv = Environment.GetEnvironmentVariable("QRA_TGA_TARGET_B") ?? "auto";
        string dryRunOutput = Environment.GetEnvironmentVariable("DRY_RUN_OUTPUT_PATH") ?? "liquidity_forecast.png";

        var rawData = await _fetcher.FetchAllDataAsync(
            fredApiKey: fredApiKey,
            forecastDays: forecastDays,
            ct: ct).ConfigureAwait(false);

        var modelResult = LiquidityModel.RunLiquidityModel(
            raw: rawData,
            forecastDays: forecastDays,
            qraTargetEnv: qraTargetEnv);

        var chartBytes = ChartBuilder.BuildLiquidityChart(modelResult, lookbackDays);
        var caption = TelegramNotifier.FormatTelegramCaption(modelResult.Metrics, forecastDays);

        if (dryRun)
        {
            await File.WriteAllBytesAsync(dryRunOutput, chartBytes, ct).ConfigureAwait(false);
            _logger.LogInformation("DRY_RUN enabled: saved chart ({Bytes} bytes) to {Path}", chartBytes.Length, dryRunOutput);
        }
        else
        {
            await TelegramNotifier.SendPhotoAsync(_httpClient, botToken, chatId, chartBytes, caption, ct).ConfigureAwait(false);
            _logger.LogInformation("Telegram report sent successfully ({Bytes} bytes PNG).", chartBytes.Length);
        }

        sw.Stop();
        var m = modelResult.Metrics;

        return new PipelineSummary(
            Status: "ok",
            AsOfDate: m.AsOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Mode: m.Mode,
            Regime: m.Regime,
            GlpCurrentB: Math.Round(m.GlpCurrentB, 2),
            UsNlCurrentB: Math.Round(m.UsNlCurrentB, 2),
            GlpForecast30dDeltaB: Math.Round(m.GlpForecast30dDeltaB, 2),
            GlpForecast45dDeltaB: Math.Round(m.GlpForecast45dDeltaB, 2),
            QraTgaTargetB: Math.Round(m.QraTgaTargetB, 2),
            QraTgaMode: m.QraTgaMode,
            DryRun: dryRun,
            ChartBytes: chartBytes.Length,
            ElapsedSec: Math.Round(sw.Elapsed.TotalSeconds, 3),
            Warnings: m.Warnings
        );
    }
}
