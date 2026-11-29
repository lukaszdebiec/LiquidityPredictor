using System.Globalization;
using System.Reflection;
using LiquidityPredictor.Models;
using SkiaSharp;

namespace LiquidityPredictor.Services;

public static class ChartBuilder
{
    private const int Width = 1800;
    private const int Height = 1050;

    private static readonly SKColor BgFig = SKColor.Parse("#0D1117");
    private static readonly SKColor BgAx = SKColor.Parse("#161B22");
    private static readonly SKColor GridColor = SKColor.Parse("#262C36");
    private static readonly SKColor TextPrimary = SKColor.Parse("#E6EDF3");
    private static readonly SKColor TextMuted = SKColor.Parse("#8B949E");
    private static readonly SKColor Cyan = SKColor.Parse("#00E5FF");
    private static readonly SKColor Amber = SKColor.Parse("#FFB300");
    private static readonly SKColor Sp500Color = SKColor.Parse("#C9D1D9").WithAlpha(185);
    private static readonly SKColor TodayRed = SKColor.Parse("#F85149");
    private static readonly SKColor ForecastShade = SKColor.Parse("#1F2937").WithAlpha(90);
    private static readonly SKColor TgaBlue = SKColor.Parse("#58A6FF");
    private static readonly SKColor Green = SKColor.Parse("#2EA043");

    private static readonly Lazy<FontBundle> Fonts = new(LoadEmbeddedFonts);

    private sealed record FontBundle(SKTypeface Regular, SKTypeface Bold, SKTypeface Mono);

    private static FontBundle LoadEmbeddedFonts()
    {
        return new FontBundle(
            LoadTypeface("DejaVuSans.ttf"),
            LoadTypeface("DejaVuSans-Bold.ttf"),
            LoadTypeface("DejaVuSansMono.ttf"));
    }

    private static SKTypeface LoadTypeface(string fileName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Embedded font resource not found: {fileName}");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Unable to open embedded font stream: {resourceName}");

        var typeface = SKTypeface.FromStream(stream);
        return typeface ?? throw new InvalidOperationException($"Skia failed to load typeface: {fileName}");
    }

    private static string FmtSignedB(double val)
    {
        var sign = val >= 0 ? "+" : "-";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}${Math.Abs(val):N0}B");
    }

    private static string FmtSignedPct(double val)
    {
        var sign = val >= 0 ? "+" : "-";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{Math.Abs(val):F2}%");
    }

    private static (double Min, double Max) ComputeRange(IEnumerable<double> values, double padRatio = 0.08, double minSpan = 1e-3)
    {
        double min = double.MaxValue;
        double max = double.MinValue;
        bool any = false;
        foreach (var v in values)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
            {
                continue;
            }
            any = true;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (!any)
        {
            return (0.0, 1.0);
        }
        double span = Math.Max(max - min, minSpan);
        return (min - span * padRatio, max + span * padRatio);
    }

    private static float MapX(DateOnly dt, int xMinDay, int xMaxDay, SKRect rect)
    {
        double t = (double)(dt.DayNumber - xMinDay) / Math.Max(1, xMaxDay - xMinDay);
        return rect.Left + (float)(t * rect.Width);
    }

    private static float MapY(double val, double yMin, double yMax, SKRect rect)
    {
        double t = (val - yMin) / Math.Max(1e-9, yMax - yMin);
        return rect.Bottom - (float)(t * rect.Height);
    }

    public static byte[] BuildLiquidityChart(LiquidityModelResult result, int lookbackDays = 180)
    {
        var fonts = Fonts.Value;
        var history = result.History;
        var forecast = result.Forecast;
        var metrics = result.Metrics;

        var asOf = metrics.AsOfDate;
        var plotStart = asOf.AddDays(-lookbackDays);
        var histView = history.Where(p => p.Date >= plotStart && p.Date <= asOf).ToList();
        if (histView.Count == 0)
        {
            histView = history;
        }

        var xMinDate = histView[0].Date;
        var xMaxDate = forecast[^1].Date.AddDays(2);
        int xMinDay = xMinDate.DayNumber;
        int xMaxDay = xMaxDate.DayNumber;

        var info = new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info)
            ?? throw new InvalidOperationException("Failed to create SkiaSharp surface.");
        var canvas = surface.Canvas;
        canvas.Clear(BgFig);

        var topRect = new SKRect(120f, 92f, Width - 125f, 745f);
        var botRect = new SKRect(120f, 780f, Width - 125f, 965f);

        using var fontTitle = new SKFont(fonts.Bold, 25f);
        using var fontBadge = new SKFont(fonts.Bold, 16f);
        using var fontAxisLabel = new SKFont(fonts.Bold, 16f);
        using var fontTick = new SKFont(fonts.Regular, 14f);
        using var fontMono = new SKFont(fonts.Mono, 14.5f);
        using var fontLegend = new SKFont(fonts.Regular, 14.5f);
        using var fontFooter = new SKFont(fonts.Regular, 13f);

        using var bgAxPaint = new SKPaint { Color = BgAx, Style = SKPaintStyle.Fill };
        using var borderPaint = new SKPaint { Color = GridColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f };
        using var gridPaint = new SKPaint
        {
            Color = GridColor.WithAlpha(210),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f,
            PathEffect = SKPathEffect.CreateDash(new[] { 6f, 6f }, 0f)
        };
        using var shadePaint = new SKPaint { Color = ForecastShade, Style = SKPaintStyle.Fill };
        using var todayLinePaint = new SKPaint
        {
            Color = TodayRed,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.2f,
            IsAntialias = true,
            PathEffect = SKPathEffect.CreateDash(new[] { 9f, 6f }, 0f)
        };

        // Draw backgrounds & forecast zone shading
        float todayX = MapX(asOf, xMinDay, xMaxDay, topRect);
        foreach (var rect in new[] { topRect, botRect })
        {
            canvas.DrawRect(rect, bgAxPaint);
            canvas.DrawRect(new SKRect(todayX, rect.Top, rect.Right, rect.Bottom), shadePaint);
        }

        // Shared vertical date ticks (roughly every ~28 days)
        int spanDays = Math.Max(1, xMaxDay - xMinDay);
        int stepDays = Math.Max(14, (int)Math.Ceiling(spanDays / 8.0 / 7.0) * 7);
        var tickDates = new List<DateOnly>();
        for (int d = xMinDay; d <= xMaxDay; d += stepDays)
        {
            tickDates.Add(DateOnly.FromDayNumber(d));
        }

        using var textMutedPaint = new SKPaint { Color = TextMuted, IsAntialias = true };
        foreach (var td in tickDates)
        {
            float tx = MapX(td, xMinDay, xMaxDay, topRect);
            canvas.DrawLine(tx, topRect.Top, tx, topRect.Bottom, gridPaint);
            canvas.DrawLine(tx, botRect.Top, tx, botRect.Bottom, gridPaint);
            var label = td.ToString("MMM dd", CultureInfo.InvariantCulture);
            canvas.DrawText(label, tx, botRect.Bottom + 22f, SKTextAlign.Center, fontTick, textMutedPaint);
        }

        // ====================================================================
        // TOP PANEL: Global Liquidity Proxy (Trillions USD) + S&P 500
        // ====================================================================
        var glpAllT = histView.Select(p => p.GlpB / 1000.0)
            .Concat(forecast.Select(p => p.GlpLowerB / 1000.0))
            .Concat(forecast.Select(p => p.GlpUpperB / 1000.0));
        var (glpMinT, glpMaxT) = ComputeRange(glpAllT, 0.10, 0.2);

        using var cyanTextPaint = new SKPaint { Color = Cyan, IsAntialias = true };
        for (int i = 0; i <= 5; i++)
        {
            double val = glpMinT + (glpMaxT - glpMinT) * i / 5.0;
            float y = MapY(val, glpMinT, glpMaxT, topRect);
            canvas.DrawLine(topRect.Left, y, topRect.Right, y, gridPaint);
            canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"${val:F2}T"), topRect.Left - 10f, y + 5f, SKTextAlign.Right, fontTick, cyanTextPaint);
        }

        // Clip top panel geometry
        canvas.Save();
        canvas.ClipRect(topRect);

        // S&P 500 (RHS)
        var spPoints = histView.Where(p => p.Sp500.HasValue).ToList();
        if (spPoints.Count > 1)
        {
            var (spMin, spMax) = ComputeRange(spPoints.Select(p => p.Sp500!.Value), 0.10, 10.0);
            using var spPath = new SKPath();
            for (int i = 0; i < spPoints.Count; i++)
            {
                float x = MapX(spPoints[i].Date, xMinDay, xMaxDay, topRect);
                float y = MapY(spPoints[i].Sp500!.Value, spMin, spMax, topRect);
                if (i == 0) spPath.MoveTo(x, y);
                else spPath.LineTo(x, y);
            }
            using var spPaint = new SKPaint
            {
                Color = Sp500Color,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.0f,
                IsAntialias = true
            };
            canvas.DrawPath(spPath, spPaint);

            canvas.Restore();
            using var spTextPaint = new SKPaint { Color = Sp500Color, IsAntialias = true };
            for (int i = 0; i <= 5; i++)
            {
                double val = spMin + (spMax - spMin) * i / 5.0;
                float y = MapY(val, spMin, spMax, topRect);
                canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"{val:N0}"), topRect.Right + 10f, y + 5f, SKTextAlign.Left, fontTick, spTextPaint);
            }
            canvas.Save();
            canvas.ClipRect(topRect);
        }

        // Uncertainty Band (+/- 1 sigma)
        if (forecast.Count > 1)
        {
            using var bandPath = new SKPath();
            for (int i = 0; i < forecast.Count; i++)
            {
                float x = MapX(forecast[i].Date, xMinDay, xMaxDay, topRect);
                float y = MapY(forecast[i].GlpUpperB / 1000.0, glpMinT, glpMaxT, topRect);
                if (i == 0) bandPath.MoveTo(x, y);
                else bandPath.LineTo(x, y);
            }
            for (int i = forecast.Count - 1; i >= 0; i--)
            {
                float x = MapX(forecast[i].Date, xMinDay, xMaxDay, topRect);
                float y = MapY(forecast[i].GlpLowerB / 1000.0, glpMinT, glpMaxT, topRect);
                bandPath.LineTo(x, y);
            }
            bandPath.Close();
            using var bandPaint = new SKPaint
            {
                Color = Amber.WithAlpha(38),
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            canvas.DrawPath(bandPath, bandPaint);
        }

        // GLP History Line
        using (var histPath = new SKPath())
        {
            for (int i = 0; i < histView.Count; i++)
            {
                float x = MapX(histView[i].Date, xMinDay, xMaxDay, topRect);
                float y = MapY(histView[i].GlpB / 1000.0, glpMinT, glpMaxT, topRect);
                if (i == 0) histPath.MoveTo(x, y);
                else histPath.LineTo(x, y);
            }
            using var histPaint = new SKPaint
            {
                Color = Cyan,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 3.0f,
                IsAntialias = true
            };
            canvas.DrawPath(histPath, histPaint);
        }

        // GLP Forecast Line (dashed)
        using (var fcPath = new SKPath())
        {
            for (int i = 0; i < forecast.Count; i++)
            {
                float x = MapX(forecast[i].Date, xMinDay, xMaxDay, topRect);
                float y = MapY(forecast[i].GlpB / 1000.0, glpMinT, glpMaxT, topRect);
                if (i == 0) fcPath.MoveTo(x, y);
                else fcPath.LineTo(x, y);
            }
            using var fcPaint = new SKPaint
            {
                Color = Amber,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 3.0f,
                IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash(new[] { 10f, 6f }, 0f)
            };
            canvas.DrawPath(fcPath, fcPaint);
        }

        // Today vertical line & label
        canvas.DrawLine(todayX, topRect.Top, todayX, topRect.Bottom, todayLinePaint);
        using (var todayTextPaint = new SKPaint { Color = TodayRed, IsAntialias = true })
        {
            canvas.DrawText("Today", todayX + 8f, topRect.Top + 26f, SKTextAlign.Left, fontBadge, todayTextPaint);
        }

        canvas.Restore(); // End topRect clip
        canvas.DrawRect(topRect, borderPaint);

        // Left & Right Y-axis titles (rotated)
        DrawRotatedAxisTitle(canvas, "Liquidity (Trillions USD)", 32f, topRect.MidY, -90f, fontAxisLabel, Cyan);
        if (spPoints.Count > 1)
        {
            DrawRotatedAxisTitle(canvas, "S&P 500 Index", Width - 26f, topRect.MidY, 90f, fontAxisLabel, Sp500Color);
        }

        // Title & Regime Badge
        int fcHorizon = Math.Max(0, forecast.Count - 1);
        using var textPrimaryPaint = new SKPaint { Color = TextPrimary, IsAntialias = true };
        var titleText = $"Global Liquidity Monitor & {fcHorizon}-Day Forecast ({asOf:yyyy-MM-dd})";
        canvas.DrawText(titleText, topRect.Left, 54f, SKTextAlign.Left, fontTitle, textPrimaryPaint);

        var badgeColor = metrics.Regime switch
        {
            "EXPANSION" => Green,
            "CONTRACTION" => TodayRed,
            _ => SKColor.Parse("#D29922")
        };
        var badgeText = $"REGIME: {metrics.Regime}";
        float badgeWidth = fontBadge.MeasureText(badgeText) + 28f;
        var badgeRect = new SKRect(topRect.Right - badgeWidth, 24f, topRect.Right, 60f);
        using (var badgeBgPaint = new SKPaint { Color = badgeColor, Style = SKPaintStyle.Fill, IsAntialias = true })
        {
            canvas.DrawRoundRect(badgeRect, 7f, 7f, badgeBgPaint);
        }
        canvas.DrawText(badgeText, badgeRect.MidX, badgeRect.MidY + 6f, SKTextAlign.Center, fontBadge, textPrimaryPaint);

        // KPI Overlay Box (top-left inside topRect)
        var spStr = metrics.Sp500Current.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{metrics.Sp500Current.Value:N0} ({FmtSignedPct(metrics.Sp500Change30dPct ?? 0.0)} 30d)")
            : "N/A";
        var kpiLines = new[]
        {
            string.Create(CultureInfo.InvariantCulture, $"GLP: ${metrics.GlpCurrentB / 1000.0:F2}T  |  US NL: ${metrics.UsNlCurrentB / 1000.0:F2}T"),
            $"7d: {FmtSignedB(metrics.GlpChange7dB)} ({FmtSignedPct(metrics.GlpChange7dPct)})  |  30d: {FmtSignedB(metrics.GlpChange30dB)} ({FmtSignedPct(metrics.GlpChange30dPct)})",
            $"+30d Fcst: {FmtSignedB(metrics.GlpForecast30dDeltaB)} ({FmtSignedPct(metrics.GlpForecast30dDeltaPct)})  |  +{fcHorizon}d: {FmtSignedB(metrics.GlpForecast45dDeltaB)}",
            $"S&P 500: {spStr}  |  Signal: {metrics.DivergenceSignal.Replace('_', ' ')}"
        };
        DrawTextBox(canvas, topRect.Left + 16f, topRect.Top + 16f, kpiLines, fontMono, textPrimaryPaint);

        // Legend Box (bottom-left inside topRect)
        DrawLegendBox(canvas, topRect.Left + 16f, topRect.Bottom - 16f, metrics.Mode, fcHorizon, spPoints.Count > 1, fontLegend, textPrimaryPaint);

        // ====================================================================
        // BOTTOM PANEL: TGA Balance ($B) + Net Treasury Liquidity Impact
        // ====================================================================
        var tgaAllB = histView.Select(p => p.TgaB).Concat(forecast.Select(p => p.TgaB));
        var (tgaMin, tgaMax) = ComputeRange(tgaAllB, 0.12, 50.0);

        using var tgaTextPaint = new SKPaint { Color = TgaBlue, IsAntialias = true };
        for (int i = 0; i <= 2; i++)
        {
            double val = tgaMin + (tgaMax - tgaMin) * i / 2.0;
            float y = MapY(val, tgaMin, tgaMax, botRect);
            canvas.DrawLine(botRect.Left, y, botRect.Right, y, gridPaint);
            canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"${val:N0}B"), botRect.Left - 10f, y + 5f, SKTextAlign.Right, fontTick, tgaTextPaint);
        }

        var impacts = forecast.Skip(1).Select(p => -p.NetIssuanceB).ToArray();
        double maxAbsImpact = impacts.Length > 0 ? Math.Max(25.0, impacts.Max(Math.Abs)) : 50.0;
        double impMin = -maxAbsImpact * 1.2;
        double impMax = maxAbsImpact * 1.2;

        canvas.Save();
        canvas.ClipRect(botRect);

        float zeroY = MapY(0.0, impMin, impMax, botRect);
        using (var zeroPaint = new SKPaint { Color = TextMuted.WithAlpha(140), StrokeWidth = 1f })
        {
            canvas.DrawLine(botRect.Left, zeroY, botRect.Right, zeroY, zeroPaint);
        }

        float barWidth = Math.Max(3f, botRect.Width / Math.Max(1, spanDays) * 0.72f);
        using var greenBarPaint = new SKPaint { Color = Green.WithAlpha(190), Style = SKPaintStyle.Fill };
        using var redBarPaint = new SKPaint { Color = TodayRed.WithAlpha(190), Style = SKPaintStyle.Fill };
        for (int i = 1; i < forecast.Count; i++)
        {
            double imp = -forecast[i].NetIssuanceB;
            if (Math.Abs(imp) < 1e-6)
            {
                continue;
            }
            float bx = MapX(forecast[i].Date, xMinDay, xMaxDay, botRect);
            float by = MapY(imp, impMin, impMax, botRect);
            var barRect = imp >= 0
                ? new SKRect(bx - barWidth / 2f, by, bx + barWidth / 2f, zeroY)
                : new SKRect(bx - barWidth / 2f, zeroY, bx + barWidth / 2f, by);
            canvas.DrawRect(barRect, imp >= 0 ? greenBarPaint : redBarPaint);
        }

        using (var tgaHistPath = new SKPath())
        {
            for (int i = 0; i < histView.Count; i++)
            {
                float x = MapX(histView[i].Date, xMinDay, xMaxDay, botRect);
                float y = MapY(histView[i].TgaB, tgaMin, tgaMax, botRect);
                if (i == 0) tgaHistPath.MoveTo(x, y);
                else tgaHistPath.LineTo(x, y);
            }
            using var tgaHistPaint = new SKPaint { Color = TgaBlue, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, IsAntialias = true };
            canvas.DrawPath(tgaHistPath, tgaHistPaint);
        }

        using (var tgaFcPath = new SKPath())
        {
            for (int i = 0; i < forecast.Count; i++)
            {
                float x = MapX(forecast[i].Date, xMinDay, xMaxDay, botRect);
                float y = MapY(forecast[i].TgaB, tgaMin, tgaMax, botRect);
                if (i == 0) tgaFcPath.MoveTo(x, y);
                else tgaFcPath.LineTo(x, y);
            }
            using var tgaFcPaint = new SKPaint
            {
                Color = TgaBlue,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.2f,
                IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash(new[] { 8f, 5f }, 0f)
            };
            canvas.DrawPath(tgaFcPath, tgaFcPaint);
        }

        canvas.DrawLine(todayX, botRect.Top, todayX, botRect.Bottom, todayLinePaint);
        canvas.Restore();
        canvas.DrawRect(botRect, borderPaint);

        // Right-side labels for Net Flow
        foreach (var val in new[] { -maxAbsImpact, 0.0, maxAbsImpact })
        {
            float y = MapY(val, impMin, impMax, botRect);
            canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"{val:+#;-#;0}"), botRect.Right + 10f, y + 5f, SKTextAlign.Left, fontTick, textMutedPaint);
        }

        DrawRotatedAxisTitle(canvas, "TGA ($B)", 32f, botRect.MidY, -90f, fontAxisLabel, TgaBlue);
        DrawRotatedAxisTitle(canvas, "Net Flow ($B)", Width - 26f, botRect.MidY, 90f, fontAxisLabel, TextMuted);

        // Footer
        var nowUtcStr = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var lagNotes = metrics.SeriesLagsDays
            .Where(kv => kv.Key is "JPNASSETS" or "ECBASSETSW" or "WALCL" && kv.Value > 10)
            .Select(kv => $"{kv.Key} lag: {kv.Value}d")
            .ToList();

        var footerParts = new List<string>
        {
            $"Generated {nowUtcStr}",
            "Sources: FRED • US Treasury DTS • TreasuryDirect TA_WS",
            string.Create(CultureInfo.InvariantCulture, $"QRA TGA Target: ${metrics.QraTgaTargetB:N0}B ({metrics.QraTgaMode})")
        };
        if (lagNotes.Count > 0)
        {
            footerParts.Add(string.Join(" | ", lagNotes));
        }
        if (metrics.Warnings.Count > 0)
        {
            footerParts.Add($"Note: {metrics.Warnings[0]}");
        }
        canvas.DrawText(string.Join("  •  ", footerParts), 24f, Height - 18f, SKTextAlign.Left, fontFooter, textMutedPaint);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void DrawRotatedAxisTitle(
        SKCanvas canvas,
        string text,
        float cx,
        float cy,
        float degrees,
        SKFont font,
        SKColor color)
    {
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(degrees);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawText(text, 0f, 5f, SKTextAlign.Center, font, paint);
        canvas.Restore();
    }

    private static void DrawTextBox(
        SKCanvas canvas,
        float left,
        float top,
        string[] lines,
        SKFont font,
        SKPaint textPaint)
    {
        float lineHeight = 21f;
        float maxWidth = lines.Max(line => font.MeasureText(line));
        var boxRect = new SKRect(left, top, left + maxWidth + 24f, top + lines.Length * lineHeight + 18f);

        using var bgPaint = new SKPaint { Color = BgFig.WithAlpha(232), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var strokePaint = new SKPaint { Color = GridColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true };
        canvas.DrawRoundRect(boxRect, 7f, 7f, bgPaint);
        canvas.DrawRoundRect(boxRect, 7f, 7f, strokePaint);

        for (int i = 0; i < lines.Length; i++)
        {
            canvas.DrawText(lines[i], left + 12f, top + 24f + i * lineHeight, SKTextAlign.Left, font, textPaint);
        }
    }

    private static void DrawLegendBox(
        SKCanvas canvas,
        float left,
        float bottom,
        string mode,
        int fcHorizon,
        bool hasSp500,
        SKFont font,
        SKPaint textPaint)
    {
        var items = new List<(string Label, SKColor Color, bool Dashed)>
        {
            (mode == "G3_GLOBAL" ? "Global Liquidity Proxy (G3)" : "US Net Liquidity", Cyan, false),
            ($"Forecast (+{fcHorizon}d)", Amber, true),
        };
        if (hasSp500)
        {
            items.Add(("S&P 500 (RHS)", Sp500Color, false));
        }

        float rowH = 22f;
        float maxW = items.Max(x => font.MeasureText(x.Label));
        float boxH = items.Count * rowH + 14f;
        var boxRect = new SKRect(left, bottom - boxH, left + maxW + 58f, bottom);

        using var bgPaint = new SKPaint { Color = BgFig.WithAlpha(225), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var strokePaint = new SKPaint { Color = GridColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true };
        canvas.DrawRoundRect(boxRect, 7f, 7f, bgPaint);
        canvas.DrawRoundRect(boxRect, 7f, 7f, strokePaint);

        for (int i = 0; i < items.Count; i++)
        {
            float yMid = boxRect.Top + 18f + i * rowH;
            using var linePaint = new SKPaint
            {
                Color = items[i].Color,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.6f,
                IsAntialias = true,
                PathEffect = items[i].Dashed ? SKPathEffect.CreateDash(new[] { 6f, 4f }, 0f) : null
            };
            canvas.DrawLine(boxRect.Left + 12f, yMid, boxRect.Left + 38f, yMid, linePaint);
            canvas.DrawText(items[i].Label, boxRect.Left + 46f, yMid + 5f, SKTextAlign.Left, font, textPaint);
        }
    }
}
