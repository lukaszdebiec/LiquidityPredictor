using System.Globalization;
using LiquidityPredictor.Models;

namespace LiquidityPredictor.Services;

public static class LiquidityModel
{
    public const double MinTgaFloorB = 50.0;
    public const double QraHalfLifeDays = 30.0;
    public const double RidgeAlpha = 10.0;

    private static readonly double[] BaseHarmonicPeriods = { 365.25, 182.625, 91.3125, 30.4375 };

    private static double?[] AlignSeriesFfill(
        SortedDictionary<DateOnly, double>? rawSeries,
        DateOnly startDate,
        int totalDays)
    {
        var aligned = new double?[totalDays];
        if (rawSeries is null || rawSeries.Count == 0)
        {
            return aligned;
        }

        using var enumerator = rawSeries.GetEnumerator();
        bool hasMore = enumerator.MoveNext();
        double? lastVal = null;

        for (int i = 0; i < totalDays; i++)
        {
            var dt = startDate.AddDays(i);
            while (hasMore && enumerator.Current.Key <= dt)
            {
                var v = enumerator.Current.Value;
                if (!double.IsNaN(v) && !double.IsInfinity(v))
                {
                    lastVal = v;
                }
                hasMore = enumerator.MoveNext();
            }
            aligned[i] = lastVal;
        }
        return aligned;
    }

    private static int? ComputeLagDays(SortedDictionary<DateOnly, double>? series, DateOnly asOfDate)
    {
        if (series is null || series.Count == 0)
        {
            return null;
        }
        DateOnly? latest = null;
        foreach (var kv in series)
        {
            if (kv.Key <= asOfDate && !double.IsNaN(kv.Value) && !double.IsInfinity(kv.Value))
            {
                latest = kv.Key;
            }
        }
        return latest.HasValue ? asOfDate.DayNumber - latest.Value.DayNumber : null;
    }

    public static (
        List<HistoryPoint> History,
        string Mode,
        Dictionary<string, int> Lags,
        List<string> Warnings) AlignAndComputeHistory(
        FetchedMarketData raw,
        int historyDays = 1095,
        int bufferDays = 45)
    {
        var asOf = raw.AsOfDate;
        var fullStart = asOf.AddDays(-(historyDays + bufferDays));
        var windowStart = asOf.AddDays(-historyDays);
        int totalDays = asOf.DayNumber - fullStart.DayNumber + 1;

        var warnings = new List<string>(raw.Warnings);
        var lags = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, series) in raw.FredSeries)
        {
            var lag = ComputeLagDays(series, asOf);
            if (lag.HasValue)
            {
                lags[name] = lag.Value;
            }
        }
        var dtsLag = ComputeLagDays(raw.DtsTga, asOf);
        if (dtsLag.HasValue)
        {
            lags["DTS_TGA"] = dtsLag.Value;
        }

        raw.FredSeries.TryGetValue("WALCL", out var walclRaw);
        raw.FredSeries.TryGetValue("WTREGEN", out var wtregenRaw);
        raw.FredSeries.TryGetValue("RRPONTSYD", out var rrpRaw);
        raw.FredSeries.TryGetValue("ECBASSETSW", out var ecbRaw);
        raw.FredSeries.TryGetValue("JPNASSETS", out var bojRaw);
        raw.FredSeries.TryGetValue("DEXUSEU", out var eurusdRaw);
        raw.FredSeries.TryGetValue("DEXJPUS", out var usdjpyRaw);
        raw.FredSeries.TryGetValue("SP500", out var sp500Raw);

        var walclM = AlignSeriesFfill(walclRaw, fullStart, totalDays);
        var wtregenM = AlignSeriesFfill(wtregenRaw, fullStart, totalDays);
        var rrpB = AlignSeriesFfill(rrpRaw, fullStart, totalDays);
        var dtsB = AlignSeriesFfill(raw.DtsTga, fullStart, totalDays);
        var ecbM = AlignSeriesFfill(ecbRaw, fullStart, totalDays);
        var boj100m = AlignSeriesFfill(bojRaw, fullStart, totalDays);
        var eurusd = AlignSeriesFfill(eurusdRaw, fullStart, totalDays);
        var usdjpy = AlignSeriesFfill(usdjpyRaw, fullStart, totalDays);
        var sp500 = AlignSeriesFfill(sp500Raw, fullStart, totalDays);

        bool hasWtregen = wtregenRaw is { Count: > 0 };
        bool useDts = raw.DtsTga.Count > 0 && dtsLag.HasValue && (dtsLag.Value <= 7 || !hasWtregen);
        if (!useDts && raw.DtsTga.Count > 0 && dtsLag is > 7)
        {
            warnings.Add($"DTS TGA stale ({dtsLag.Value}d); using FRED WTREGEN fallback");
        }

        int lastIdx = totalDays - 1;
        bool hasG3 = ecbM[lastIdx].HasValue
            && boj100m[lastIdx].HasValue
            && eurusd[lastIdx] is > 0
            && usdjpy[lastIdx] is > 0;

        string mode = hasG3 ? "G3_GLOBAL" : "US_ONLY";
        if (!hasG3)
        {
            warnings.Add("ECB/BoJ data incomplete; degraded to US Net Liquidity Only");
        }

        var history = new List<HistoryPoint>();
        for (int i = 0; i < totalDays; i++)
        {
            var dt = fullStart.AddDays(i);
            if (dt < windowStart)
            {
                continue;
            }

            if (!walclM[i].HasValue || !rrpB[i].HasValue)
            {
                continue;
            }

            double fedVal = walclM[i]!.Value / 1000.0;
            double rrpVal = rrpB[i]!.Value;
            double? wtVal = wtregenM[i].HasValue ? wtregenM[i]!.Value / 1000.0 : null;
            double? tgaVal = useDts ? (dtsB[i] ?? wtVal) : (wtVal ?? dtsB[i]);
            if (!tgaVal.HasValue)
            {
                continue;
            }

            double usNlVal = fedVal - tgaVal.Value - rrpVal;
            double? ecbUsdVal = null;
            double? bojUsdVal = null;
            double glpVal;

            if (hasG3)
            {
                if (!ecbM[i].HasValue || !boj100m[i].HasValue || eurusd[i] is not > 0 || usdjpy[i] is not > 0)
                {
                    continue;
                }
                ecbUsdVal = (ecbM[i]!.Value / 1000.0) * eurusd[i]!.Value;
                bojUsdVal = (boj100m[i]!.Value * 0.1) / usdjpy[i]!.Value;
                glpVal = usNlVal + ecbUsdVal.Value + bojUsdVal.Value;
            }
            else
            {
                glpVal = usNlVal;
            }

            history.Add(new HistoryPoint(
                Date: dt,
                FedB: fedVal,
                TgaB: tgaVal.Value,
                RrpB: rrpVal,
                UsNlB: usNlVal,
                EcbUsdB: ecbUsdVal,
                BojUsdB: bojUsdVal,
                GlpB: glpVal,
                Sp500: sp500[i]
            ));
        }

        if (history.Count == 0 || history[^1].Date != asOf)
        {
            throw new InvalidOperationException("Aligned history has no valid GLP observation on as_of_date.");
        }

        return (history, mode, lags, warnings.Distinct(StringComparer.Ordinal).ToList());
    }

    public static Dictionary<DateOnly, double> ComputeNetTreasuryIssuance(
        DateOnly asOfDate,
        int forecastDays,
        IReadOnlyList<TreasuryAuctionEvent> upcomingAuctions,
        IReadOnlyList<TreasuryAuctionEvent> announcedAuctions,
        IReadOnlyList<TreasuryAuctionEvent> maturingSecurities)
    {
        var startFc = asOfDate.AddDays(1);
        var endFc = asOfDate.AddDays(forecastDays);

        var result = new Dictionary<DateOnly, double>(forecastDays);
        for (int h = 1; h <= forecastDays; h++)
        {
            result[asOfDate.AddDays(h)] = 0.0;
        }

        var termLookup = new Dictionary<(string Type, string Term), double>();
        var typeLookup = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var ev in announcedAuctions.OrderBy(e => e.IssueDate ?? DateOnly.MinValue))
        {
            if (ev.OfferingAmountB is not > 0)
            {
                continue;
            }
            var secType = ev.SecurityType.Trim().ToLowerInvariant();
            var secTerm = ev.SecurityTerm.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(secType) && !string.IsNullOrEmpty(secTerm))
            {
                termLookup[(secType, secTerm)] = ev.OfferingAmountB.Value;
            }
            if (!string.IsNullOrEmpty(secType))
            {
                typeLookup[secType] = ev.OfferingAmountB.Value;
            }
        }

        var grossByKey = new Dictionary<(string Cusip, string IssueDate, string Type, string Term), (DateOnly IssueDate, double AmountB, bool Explicit)>();
        var combinedIssues = announcedAuctions.Concat(upcomingAuctions).ToList();

        for (int idx = 0; idx < combinedIssues.Count; idx++)
        {
            var ev = combinedIssues[idx];
            if (!ev.IssueDate.HasValue)
            {
                continue;
            }
            var issueDt = ev.IssueDate.Value;
            if (issueDt < startFc || issueDt > endFc)
            {
                continue;
            }

            var secType = ev.SecurityType.Trim().ToLowerInvariant();
            var secTerm = ev.SecurityTerm.Trim().ToLowerInvariant();
            var cusipKey = string.IsNullOrWhiteSpace(ev.Cusip) ? $"__NO_CUSIP_{idx}" : ev.Cusip.Trim();
            var key = (cusipKey, issueDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), secType, secTerm);

            double? amt = ev.OfferingAmountB is > 0 ? ev.OfferingAmountB : null;
            bool isExplicit = amt.HasValue;
            if (!amt.HasValue && termLookup.TryGetValue((secType, secTerm), out var termAmt))
            {
                amt = termAmt;
            }
            if (!amt.HasValue && typeLookup.TryGetValue(secType, out var typeAmt))
            {
                amt = typeAmt;
            }
            if (amt is not > 0)
            {
                continue;
            }

            if (!grossByKey.TryGetValue(key, out var prev) || isExplicit || !prev.Explicit)
            {
                grossByKey[key] = (issueDt, amt.Value, isExplicit);
            }
        }

        foreach (var entry in grossByKey.Values)
        {
            result[entry.IssueDate] += entry.AmountB;
        }

        var matByKey = new Dictionary<(string Cusip, string IssueDate, string MatDate, string Type, string Term), TreasuryAuctionEvent>();
        for (int idx = 0; idx < maturingSecurities.Count; idx++)
        {
            var ev = maturingSecurities[idx];
            if (!ev.MaturityDate.HasValue)
            {
                continue;
            }
            var matDt = ev.MaturityDate.Value;
            if (matDt < startFc || matDt > endFc)
            {
                continue;
            }

            var secType = ev.SecurityType.Trim().ToLowerInvariant();
            var secTerm = ev.SecurityTerm.Trim().ToLowerInvariant();
            var cusipKey = string.IsNullOrWhiteSpace(ev.Cusip) ? $"__NO_CUSIP_{idx}" : ev.Cusip.Trim();
            var issueKey = ev.IssueDate.HasValue ? ev.IssueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
            var matKey = matDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var key = (cusipKey, issueKey, matKey, secType, secTerm);

            if (!matByKey.TryGetValue(key, out var prev))
            {
                matByKey[key] = ev;
            }
            else
            {
                int prevScore = (prev.TotalAcceptedB.HasValue ? 1 : 0) + (prev.SomaAcceptedB.HasValue ? 1 : 0);
                int currScore = (ev.TotalAcceptedB.HasValue ? 1 : 0) + (ev.SomaAcceptedB.HasValue ? 1 : 0);
                if (currScore > prevScore)
                {
                    matByKey[key] = ev;
                }
            }
        }

        foreach (var ev in matByKey.Values)
        {
            if (!ev.MaturityDate.HasValue)
            {
                continue;
            }
            var matDt = ev.MaturityDate.Value;
            double total = ev.TotalAcceptedB ?? ev.OfferingAmountB ?? 0.0;
            if (total <= 0.0)
            {
                continue;
            }
            double soma = ev.SomaAcceptedB ?? (ev.SecurityType.Contains("bill", StringComparison.OrdinalIgnoreCase) ? 0.0 : 0.05 * total);
            double privMaturing = Math.Max(0.0, total - soma);
            result[matDt] -= privMaturing;
        }

        return result;
    }

    public static (double TargetB, string Mode) ResolveQraTgaTarget(
        IReadOnlyList<double> tgaHistory,
        string? qraTargetEnv = "auto")
    {
        double autoVal = 750.0;
        if (tgaHistory.Count > 0)
        {
            var tail = tgaHistory.Skip(Math.Max(0, tgaHistory.Count - 90)).ToArray();
            autoVal = Median(tail);
        }
        autoVal = Math.Max(MinTgaFloorB, autoVal);

        var rawEnv = (qraTargetEnv ?? "auto").Trim();
        if (string.IsNullOrEmpty(rawEnv) || rawEnv.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return (autoVal, "auto");
        }

        if (double.TryParse(rawEnv, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && !double.IsNaN(parsed) && !double.IsInfinity(parsed))
        {
            return (Math.Max(MinTgaFloorB, parsed), "manual");
        }

        return (autoVal, "auto");
    }

    public static Dictionary<(int Month, int Day), double> EstimateTgaSeasonalProfile(IReadOnlyList<HistoryPoint> history)
    {
        var result = new Dictionary<(int Month, int Day), double>();
        if (history.Count < 2)
        {
            return result;
        }

        var diffsByCal = new Dictionary<(int Month, int Day), List<double>>();
        for (int i = 1; i < history.Count; i++)
        {
            double diff = history[i].TgaB - history[i - 1].TgaB;
            var key = (history[i].Date.Month, history[i].Date.Day);
            if (!diffsByCal.TryGetValue(key, out var list))
            {
                list = new List<double>();
                diffsByCal[key] = list;
            }
            list.Add(diff);
        }

        // Leap-year calendar (366 days) for smooth cyclic 3-day window.
        var calStart = new DateOnly(2024, 1, 1);
        const int calDays = 366;
        var rawCal = new double[calDays];
        for (int i = 0; i < calDays; i++)
        {
            var dt = calStart.AddDays(i);
            if (diffsByCal.TryGetValue((dt.Month, dt.Day), out var vals) && vals.Count > 0)
            {
                rawCal[i] = Median(vals);
            }
        }

        for (int i = 0; i < calDays; i++)
        {
            var prev = rawCal[(i - 1 + calDays) % calDays];
            var curr = rawCal[i];
            var next = rawCal[(i + 1) % calDays];
            var dt = calStart.AddDays(i);
            result[(dt.Month, dt.Day)] = (prev + curr + next) / 3.0;
        }

        return result;
    }

    private static double FitOlsSlope(IReadOnlyList<double> values, int lookback, double minSlope, double maxSlope)
    {
        int count = Math.Min(values.Count, lookback);
        if (count < 10)
        {
            return 0.0;
        }
        int offset = values.Count - count;
        double xMean = (count - 1) / 2.0;
        double ySum = 0.0;
        for (int i = 0; i < count; i++)
        {
            ySum += values[offset + i];
        }
        double yMean = ySum / count;

        double num = 0.0;
        double den = 0.0;
        for (int i = 0; i < count; i++)
        {
            double dx = i - xMean;
            num += dx * (values[offset + i] - yMean);
            den += dx * dx;
        }
        if (den <= 0.0)
        {
            return 0.0;
        }
        return Math.Clamp(num / den, minSlope, maxSlope);
    }

    private static double[] FitHarmonicCycle(IReadOnlyList<double> exTga, int forecastDays)
    {
        var output = new double[forecastDays + 1];
        int n = exTga.Count;
        if (n < 60)
        {
            return output;
        }

        // Centered 90-day moving average detrending (min_periods=15 behavior at edges).
        var residuals = new double[n];
        const int halfWin = 45;
        for (int i = 0; i < n; i++)
        {
            int left = Math.Max(0, i - halfWin);
            int right = Math.Min(n - 1, i + halfWin);
            double sum = 0.0;
            for (int j = left; j <= right; j++)
            {
                sum += exTga[j];
            }
            residuals[i] = exTga[i] - sum / (right - left + 1);
        }

        // Discover up to 2 dominant DFT periods in [20, 120] days (> 3x median band power).
        var periods = new List<double>(BaseHarmonicPeriods);
        if (n >= 120)
        {
            double resMean = residuals.Average();
            int maxK = n / 2;
            var bandCandidates = new List<(double Period, double Power)>();

            for (int k = 1; k <= maxK; k++)
            {
                double period = (double)n / k;
                if (period < 20.0 || period > 120.0)
                {
                    continue;
                }
                double re = 0.0;
                double im = 0.0;
                double w = 2.0 * Math.PI * k / n;
                for (int t = 0; t < n; t++)
                {
                    double val = residuals[t] - resMean;
                    re += val * Math.Cos(w * t);
                    im -= val * Math.Sin(w * t);
                }
                bandCandidates.Add((period, re * re + im * im));
            }

            if (bandCandidates.Count > 0)
            {
                double medPower = Median(bandCandidates.Select(c => c.Power).ToArray());
                int added = 0;
                foreach (var cand in bandCandidates.OrderByDescending(c => c.Power))
                {
                    if (cand.Power <= 3.0 * Math.Max(medPower, 1e-9))
                    {
                        break;
                    }
                    if (periods.All(p => Math.Abs(cand.Period - p) >= 5.0))
                    {
                        periods.Add(cand.Period);
                        added++;
                        if (added >= 2)
                        {
                            break;
                        }
                    }
                }
            }
        }

        int pCount = periods.Count * 2;
        var xtx = new double[pCount, pCount];
        var xty = new double[pCount];
        var row = new double[pCount];

        for (int t = 0; t < n; t++)
        {
            for (int j = 0; j < periods.Count; j++)
            {
                double angle = 2.0 * Math.PI * t / periods[j];
                row[2 * j] = Math.Sin(angle);
                row[2 * j + 1] = Math.Cos(angle);
            }

            double y = residuals[t];
            for (int a = 0; a < pCount; a++)
            {
                xty[a] += row[a] * y;
                for (int b = a; b < pCount; b++)
                {
                    xtx[a, b] += row[a] * row[b];
                }
            }
        }

        for (int a = 0; a < pCount; a++)
        {
            for (int b = 0; b < a; b++)
            {
                xtx[a, b] = xtx[b, a];
            }
            xtx[a, a] += RidgeAlpha;
        }

        var weights = SolveLinearSystem(xtx, xty);

        double baseVal = 0.0;
        for (int h = 0; h <= forecastDays; h++)
        {
            double t = (n - 1) + h;
            double val = 0.0;
            for (int j = 0; j < periods.Count; j++)
            {
                double angle = 2.0 * Math.PI * t / periods[j];
                val += weights[2 * j] * Math.Sin(angle) + weights[2 * j + 1] * Math.Cos(angle);
            }
            if (h == 0)
            {
                baseVal = val;
                output[0] = 0.0;
            }
            else
            {
                output[h] = val - baseVal;
            }
        }
        return output;
    }

    private static double[] SolveLinearSystem(double[,] matrix, double[] rhs)
    {
        int n = rhs.Length;
        var a = (double[,])matrix.Clone();
        var b = (double[])rhs.Clone();

        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            double maxAbs = Math.Abs(a[col, col]);
            for (int r = col + 1; r < n; r++)
            {
                double val = Math.Abs(a[r, col]);
                if (val > maxAbs)
                {
                    maxAbs = val;
                    pivot = r;
                }
            }

            if (pivot != col)
            {
                for (int c = col; c < n; c++)
                {
                    (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
                }
                (b[col], b[pivot]) = (b[pivot], b[col]);
            }

            double diag = a[col, col];
            if (Math.Abs(diag) < 1e-12)
            {
                continue;
            }

            for (int r = col + 1; r < n; r++)
            {
                double factor = a[r, col] / diag;
                for (int c = col; c < n; c++)
                {
                    a[r, c] -= factor * a[col, c];
                }
                b[r] -= factor * b[col];
            }
        }

        var x = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double sum = b[i];
            for (int j = i + 1; j < n; j++)
            {
                sum -= a[i, j] * x[j];
            }
            x[i] = Math.Abs(a[i, i]) > 1e-12 ? sum / a[i, i] : 0.0;
        }
        return x;
    }

    public static (List<ForecastPoint> Forecast, double QraTargetB, string QraMode) ForecastLiquidity(
        IReadOnlyList<HistoryPoint> history,
        IReadOnlyDictionary<DateOnly, double> netIssuanceB,
        int forecastDays = 45,
        string? qraTargetEnv = "auto",
        string mode = "G3_GLOBAL")
    {
        var last = history[^1];
        var asOf = last.Date;

        var tgaSeries = history.Select(p => p.TgaB).ToArray();
        var (qraTargetB, qraMode) = ResolveQraTgaTarget(tgaSeries, qraTargetEnv);
        var seasonalProfile = EstimateTgaSeasonalProfile(history);
        bool hasIssuance = netIssuanceB.Values.Any(v => Math.Abs(v) > 1e-9);
        double kappa = 1.0 - Math.Pow(0.5, 1.0 / QraHalfLifeDays);

        // 1. TGA trajectory
        var tgaFc = new double[forecastDays + 1];
        var netIssArr = new double[forecastDays + 1];
        var liqImpactTga = new double[forecastDays + 1];
        tgaFc[0] = last.TgaB;

        for (int h = 1; h <= forecastDays; h++)
        {
            var dt = asOf.AddDays(h);
            double issH = netIssuanceB.GetValueOrDefault(dt, 0.0);
            netIssArr[h] = issH;
            double muCal = seasonalProfile.GetValueOrDefault((dt.Month, dt.Day), 0.0);

            double wIss;
            if (!hasIssuance)
            {
                wIss = 0.0;
            }
            else if (h <= 10)
            {
                wIss = 0.65;
            }
            else if (h <= 21)
            {
                wIss = 0.65 * (21 - h) / 11.0;
            }
            else
            {
                wIss = 0.0;
            }

            double tgaNext = tgaFc[h - 1]
                + wIss * issH
                + (1.0 - wIss) * muCal
                + kappa * (qraTargetB - tgaFc[h - 1]);
            tgaFc[h] = Math.Max(MinTgaFloorB, tgaNext);
            liqImpactTga[h] = -(tgaFc[h] - last.TgaB);
        }

        // 2. Central banks & ON RRP trends
        double fedSlope = FitOlsSlope(history.Select(p => p.FedB).ToArray(), 90, -3.5, 3.5);
        double rrpSlope = FitOlsSlope(history.Select(p => p.RrpB).ToArray(), 90, -10.0, 10.0);
        double fxCbSlope = 0.0;
        if (mode == "G3_GLOBAL")
        {
            var fxCbVals = history.Select(p => (p.EcbUsdB ?? 0.0) + (p.BojUsdB ?? 0.0)).ToArray();
            fxCbSlope = FitOlsSlope(fxCbVals, 90, -5.0, 5.0);
        }

        // 3. Harmonic + DFT cycle on non-TGA liquidity
        var exTga = history.Select(p => p.GlpB + p.TgaB).ToArray();
        var liqImpactCycle = FitHarmonicCycle(exTga, forecastDays);

        // 4. Uncertainty band (+/- 1 sigma)
        var glpDiffs = new List<double>();
        int diffStart = Math.Max(1, history.Count - 180);
        for (int i = diffStart; i < history.Count; i++)
        {
            glpDiffs.Add(history[i].GlpB - history[i - 1].GlpB);
        }
        double sigma1d = glpDiffs.Count >= 2 ? Math.Clamp(SampleStdDev(glpDiffs), 5.0, 120.0) : 25.0;

        var forecast = new List<ForecastPoint>(forecastDays + 1);
        for (int h = 0; h <= forecastDays; h++)
        {
            var dt = asOf.AddDays(h);
            double deltaFed = fedSlope * h;
            double deltaRrpRaw = h > 0
                ? rrpSlope * 0.95 * (1.0 - Math.Pow(0.95, h)) / (1.0 - 0.95)
                : 0.0;
            double rrpFc = Math.Max(0.0, last.RrpB + deltaRrpRaw);
            double liqImpactRrp = -(rrpFc - last.RrpB);

            double deltaFxCb = h > 0
                ? fxCbSlope * 0.94 * (1.0 - Math.Pow(0.94, h)) / (1.0 - 0.94)
                : 0.0;

            double liqImpactCbRrp = deltaFed + liqImpactRrp + deltaFxCb;
            double glpFc = last.GlpB + liqImpactTga[h] + liqImpactCbRrp + liqImpactCycle[h];
            double halfWidth = sigma1d * Math.Sqrt(h);

            forecast.Add(new ForecastPoint(
                Date: dt,
                GlpB: glpFc,
                GlpLowerB: glpFc - halfWidth,
                GlpUpperB: glpFc + halfWidth,
                TgaB: tgaFc[h],
                RrpB: rrpFc,
                NetIssuanceB: netIssArr[h],
                LiquidityImpactTgaB: liqImpactTga[h],
                LiquidityImpactCbRrpB: liqImpactCbRrp,
                LiquidityImpactCycleB: liqImpactCycle[h]
            ));
        }

        return (forecast, qraTargetB, qraMode);
    }

    public static LiquidityModelResult RunLiquidityModel(
        FetchedMarketData raw,
        int forecastDays = 45,
        int historyDays = 1095,
        string? qraTargetEnv = "auto")
    {
        var (history, mode, lags, warnings) = AlignAndComputeHistory(raw, historyDays);
        var last = history[^1];
        var asOf = last.Date;

        var netIssuance = ComputeNetTreasuryIssuance(
            asOf,
            forecastDays,
            raw.UpcomingAuctions,
            raw.AnnouncedAuctions,
            raw.MaturingSecurities);

        var (forecast, qraTargetB, qraMode) = ForecastLiquidity(
            history,
            netIssuance,
            forecastDays,
            qraTargetEnv,
            mode);

        var (glp7dB, glp7dPct) = LookupChange(history, p => p.GlpB, asOf, 7);
        var (glp30dB, glp30dPct) = LookupChange(history, p => p.GlpB, asOf, 30);
        var (usNl7dB, _) = LookupChange(history, p => p.UsNlB, asOf, 7);
        var (usNl30dB, _) = LookupChange(history, p => p.UsNlB, asOf, 30);

        int fc30Idx = Math.Min(30, forecastDays);
        double fc30Val = forecast[fc30Idx].GlpB;
        double fc30DeltaB = fc30Val - last.GlpB;
        double fc30DeltaPct = Math.Abs(last.GlpB) > 1e-9 ? fc30DeltaB / Math.Abs(last.GlpB) * 100.0 : 0.0;

        double fcEndVal = forecast[^1].GlpB;
        double fcEndDeltaB = fcEndVal - last.GlpB;
        double fcEndDeltaPct = Math.Abs(last.GlpB) > 1e-9 ? fcEndDeltaB / Math.Abs(last.GlpB) * 100.0 : 0.0;

        string regime = fc30DeltaB > 100.0
            ? "EXPANSION"
            : (fc30DeltaB < -100.0 ? "CONTRACTION" : "NEUTRAL");

        double? sp500Curr = last.Sp500;
        double? sp50030dPct = null;
        if (sp500Curr.HasValue)
        {
            var spHistory = history.Where(p => p.Sp500.HasValue).ToList();
            if (spHistory.Count > 0)
            {
                var (_, pct) = LookupChange(spHistory, p => p.Sp500!.Value, asOf, 30);
                sp50030dPct = pct;
            }
        }

        string divergence = ClassifyDivergence(glp30dPct, sp50030dPct);

        double netIss14d = 0.0;
        for (int h = 1; h <= Math.Min(14, forecastDays); h++)
        {
            netIss14d += netIssuance.GetValueOrDefault(asOf.AddDays(h), 0.0);
        }

        foreach (var (name, lagDays) in lags)
        {
            if (lagDays > 45)
            {
                warnings.Add($"{name} lag: {lagDays}d");
            }
        }

        var metrics = new LiquidityMetrics(
            AsOfDate: asOf,
            Mode: mode,
            Regime: regime,
            GlpCurrentB: last.GlpB,
            GlpChange7dB: glp7dB,
            GlpChange7dPct: glp7dPct,
            GlpChange30dB: glp30dB,
            GlpChange30dPct: glp30dPct,
            GlpForecast30dB: fc30Val,
            GlpForecast30dDeltaB: fc30DeltaB,
            GlpForecast30dDeltaPct: fc30DeltaPct,
            GlpForecast45dB: fcEndVal,
            GlpForecast45dDeltaB: fcEndDeltaB,
            GlpForecast45dDeltaPct: fcEndDeltaPct,
            UsNlCurrentB: last.UsNlB,
            UsNlChange7dB: usNl7dB,
            UsNlChange30dB: usNl30dB,
            FedCurrentB: last.FedB,
            TgaCurrentB: last.TgaB,
            RrpCurrentB: last.RrpB,
            EcbUsdCurrentB: last.EcbUsdB,
            BojUsdCurrentB: last.BojUsdB,
            Sp500Current: sp500Curr,
            Sp500Change30dPct: sp50030dPct,
            DivergenceSignal: divergence,
            NetIssuance14dB: netIss14d,
            QraTgaTargetB: qraTargetB,
            QraTgaMode: qraMode,
            SeriesLagsDays: lags,
            Warnings: warnings.Distinct(StringComparer.Ordinal).ToList()
        );

        return new LiquidityModelResult(history, forecast, metrics);
    }

    private static (double Delta, double Pct) LookupChange(
        IReadOnlyList<HistoryPoint> history,
        Func<HistoryPoint, double> selector,
        DateOnly asOf,
        int days)
    {
        double curr = selector(history[^1]);
        var target = asOf.AddDays(-days);
        double prev = selector(history[0]);
        for (int i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].Date <= target)
            {
                prev = selector(history[i]);
                break;
            }
        }
        double delta = curr - prev;
        double pct = Math.Abs(prev) > 1e-9 ? delta / Math.Abs(prev) * 100.0 : 0.0;
        return (delta, pct);
    }

    private static string ClassifyDivergence(double glp30dPct, double? sp50030dPct)
    {
        if (!sp50030dPct.HasValue)
        {
            return "N/A";
        }
        if (glp30dPct > 0.5 && sp50030dPct.Value < -1.0)
        {
            return "BULLISH_DIVERGENCE";
        }
        if (glp30dPct < -0.5 && sp50030dPct.Value > 1.0)
        {
            return "BEARISH_DIVERGENCE";
        }
        return "ALIGNED";
    }

    private static double Median(IReadOnlyList<double> values)
    {
        var copy = values.ToArray();
        Array.Sort(copy);
        int n = copy.Length;
        if (n == 0)
        {
            return 0.0;
        }
        return (n % 2 == 1) ? copy[n / 2] : 0.5 * (copy[n / 2 - 1] + copy[n / 2]);
    }

    private static double SampleStdDev(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
        {
            return 0.0;
        }
        double mean = values.Average();
        double sumSq = 0.0;
        foreach (var v in values)
        {
            double d = v - mean;
            sumSq += d * d;
        }
        return Math.Sqrt(sumSq / (values.Count - 1));
    }
}
