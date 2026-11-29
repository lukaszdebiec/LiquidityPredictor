using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LiquidityPredictor.Json;
using LiquidityPredictor.Models;

namespace LiquidityPredictor.Services;

public static class TelegramNotifier
{
    public const int CaptionLimit = 1024;
    private static readonly HashSet<char> MdV2SpecialChars = new("_*[]()~`>#+-=|{}.!");

    public static string EscapeMdV2(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        var sb = new StringBuilder(text.Length * 2);
        foreach (char ch in text)
        {
            if (ch == '\\' || MdV2SpecialChars.Contains(ch))
            {
                sb.Append('\\');
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string SignedB(double val)
    {
        var sign = val >= 0 ? "+" : "-";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}${Math.Abs(val):N0}B");
    }

    private static string SignedPct(double val)
    {
        var sign = val >= 0 ? "+" : "-";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{Math.Abs(val):F2}%");
    }

    public static string FormatTelegramCaption(LiquidityMetrics metrics, int forecastDays = 45)
    {
        string badge = metrics.Regime switch
        {
            "EXPANSION" => "🟢",
            "CONTRACTION" => "🔴",
            _ => "🟡"
        };

        string divLabel = metrics.DivergenceSignal switch
        {
            "BULLISH_DIVERGENCE" => "Bullish Divergence (Liq ↑ / SPX ↓)",
            "BEARISH_DIVERGENCE" => "Bearish Divergence (Liq ↓ / SPX ↑)",
            "ALIGNED" => "Aligned",
            _ => "N/A"
        };

        string dateStr = EscapeMdV2(metrics.AsOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string regimeStr = EscapeMdV2(metrics.Regime);
        string modeLabel = metrics.Mode == "G3_GLOBAL"
            ? "Global Liquidity \\(G3\\)"
            : "US Net Liquidity Only";

        string glpCurrT = EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"${metrics.GlpCurrentB / 1000.0:F2}T"));
        string glp7d = EscapeMdV2($"{SignedB(metrics.GlpChange7dB)} ({SignedPct(metrics.GlpChange7dPct)})");
        string glp30d = EscapeMdV2($"{SignedB(metrics.GlpChange30dB)} ({SignedPct(metrics.GlpChange30dPct)})");
        string fc30 = EscapeMdV2($"{SignedB(metrics.GlpForecast30dDeltaB)} ({SignedPct(metrics.GlpForecast30dDeltaPct)})");
        string fcEnd = EscapeMdV2($"{SignedB(metrics.GlpForecast45dDeltaB)} ({SignedPct(metrics.GlpForecast45dDeltaPct)})");

        string usNlT = EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"${metrics.UsNlCurrentB / 1000.0:F2}T"));
        string fedB = EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"${metrics.FedCurrentB:N0}B"));
        string tgaB = EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"${metrics.TgaCurrentB:N0}B"));
        string rrpB = EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"${metrics.RrpCurrentB:N0}B"));

        string spText = metrics.Sp500Current.HasValue && metrics.Sp500Change30dPct.HasValue
            ? EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"{metrics.Sp500Current.Value:N0} ({SignedPct(metrics.Sp500Change30dPct.Value)} 30d)"))
            : EscapeMdV2("N/A");
        string divText = EscapeMdV2(divLabel);

        string flowDir = metrics.NetIssuance14dB > 0 ? "drenaż TGA" : "zastrzyk płynności";
        string tsyText = EscapeMdV2($"{SignedB(metrics.NetIssuance14dB)} ({flowDir})");
        string qraText = EscapeMdV2(string.Create(CultureInfo.InvariantCulture, $"${metrics.QraTgaTargetB:N0}B ({metrics.QraTgaMode})"));

        var coreLines = new[]
        {
            $"{badge} *Liquidity Monitor \\| {dateStr}*",
            $"Reżim \\(\\+30d\\): *{regimeStr}*",
            "",
            $"*{modeLabel}:* `{glpCurrT}`",
            $"• Zmiana 7d: `{glp7d}`",
            $"• Zmiana 30d: `{glp30d}`",
            $"• Prognoza \\+30d: `{fc30}`",
            $"• Prognoza \\+{forecastDays}d: `{fcEnd}`",
            "",
            $"*US Net Liquidity:* `{usNlT}`",
            $"• Fed: `{fedB}` \\| TGA: `{tgaB}` \\| RRP: `{rrpB}`",
            "",
            $"*S&P 500:* `{spText}`",
            $"• Dywergencja: {divText}",
            $"*US Treasury \\(14d net\\):* `{tsyText}`",
            $"• Kotwica QRA TGA: `{qraText}`"
        };

        string caption = string.Join("\n", coreLines);

        if (metrics.Warnings.Count > 0)
        {
            string warnSummary = string.Join("; ", metrics.Warnings.Take(2));
            string warnLine = $"\n⚠️ _{EscapeMdV2(warnSummary)}_";
            if (caption.Length + warnLine.Length <= CaptionLimit)
            {
                caption += warnLine;
            }
        }

        if (caption.Length > CaptionLimit)
        {
            var trimmed = new List<string>();
            int runningLen = 0;
            foreach (var line in coreLines)
            {
                int extra = line.Length + (trimmed.Count > 0 ? 1 : 0);
                if (runningLen + extra > CaptionLimit)
                {
                    break;
                }
                trimmed.Add(line);
                runningLen += extra;
            }
            caption = string.Join("\n", trimmed);
            if (caption.Length > CaptionLimit)
            {
                caption = caption[..CaptionLimit];
            }
        }

        return caption;
    }

    public static async Task<TelegramResponse> SendPhotoAsync(
        HttpClient httpClient,
        string botToken,
        string chatId,
        byte[] imageBytes,
        string caption,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(botToken) || string.IsNullOrWhiteSpace(chatId))
        {
            throw new ArgumentException("TELEGRAM_BOT_TOKEN and TELEGRAM_CHAT_ID must be non-empty.");
        }

        var url = $"https://api.telegram.org/bot{botToken}/sendPhoto";
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(chatId), "chat_id");
        form.Add(new StringContent(caption.Length > CaptionLimit ? caption[..CaptionLimit] : caption), "caption");
        form.Add(new StringContent("MarkdownV2"), "parse_mode");

        var fileContent = new ByteArrayContent(imageBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "photo", "liquidity_forecast.png");

        HttpResponseMessage response;
        try
        {
            response = await httpClient.PostAsync(url, form, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Telegram sendPhoto request failed: {ex.GetType().Name}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var snippet = body.Length > 300 ? body[..300] : body;
                throw new InvalidOperationException($"Telegram sendPhoto HTTP {(int)response.StatusCode}: {snippet}");
            }

            var parsed = JsonSerializer.Deserialize(body, AppJsonContext.Default.TelegramResponse);
            if (parsed is null || !parsed.Ok)
            {
                throw new InvalidOperationException($"Telegram sendPhoto error: {parsed?.Description ?? "unknown error"}");
            }
            return parsed;
        }
    }
}
