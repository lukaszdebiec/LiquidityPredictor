using LiquidityPredictor.Models;
using LiquidityPredictor.Services;
using Xunit;

namespace LiquidityPredictor.Tests;

public sealed class LiquidityModelTests
{
    private static FetchedMarketData BuildSyntheticRaw(
        int days = 220,
        bool includeG3 = true,
        bool includeSp500 = true,
        double rrpStart = 400.0,
        double rrpSlope = 0.0,
        double tgaLevel = 800.0,
        int dtsStaleDays = 0)
    {
        var asOf = new DateOnly(2026, 11, 29);
        var start = asOf.AddDays(-(days + 45));
        int totalDays = asOf.DayNumber - start.DayNumber + 1;

        var walcl = new SortedDictionary<DateOnly, double>();
        var wtregen = new SortedDictionary<DateOnly, double>();
        var rrp = new SortedDictionary<DateOnly, double>();
        var dts = new SortedDictionary<DateOnly, double>();
        var ecb = new SortedDictionary<DateOnly, double>();
        var boj = new SortedDictionary<DateOnly, double>();
        var eurusd = new SortedDictionary<DateOnly, double>();
        var usdjpy = new SortedDictionary<DateOnly, double>();
        var sp500 = new SortedDictionary<DateOnly, double>();

        var dtsEnd = asOf.AddDays(-dtsStaleDays);
        int wedIdx = 0;

        for (int i = 0; i < totalDays; i++)
        {
            var dt = start.AddDays(i);
            if (dt.DayOfWeek == DayOfWeek.Wednesday)
            {
                walcl[dt] = 7_000_000.0 + wedIdx * 1000.0;
                wtregen[dt] = tgaLevel * 1000.0;
                wedIdx++;
            }

            rrp[dt] = Math.Max(0.0, rrpStart + rrpSlope * i);

            if (dt <= dtsEnd)
            {
                dts[dt] = tgaLevel + 15.0 * Math.Sin(2.0 * Math.PI * i / 30.0);
            }

            if (includeG3)
            {
                if (dt.DayOfWeek == DayOfWeek.Friday)
                {
                    ecb[dt] = 6_000_000.0;
                }
                if (dt.Day == 1 || dt == start || dt == asOf)
                {
                    boj[dt] = 7_500_000.0;
                }
                eurusd[dt] = 1.10;
                usdjpy[dt] = 150.0;
            }

            if (includeSp500)
            {
                sp500[dt] = 5800.0 + 200.0 * i / Math.Max(1, totalDays - 1);
            }
        }

        return new FetchedMarketData
        {
            AsOfDate = asOf,
            FredSeries = new Dictionary<string, SortedDictionary<DateOnly, double>>(StringComparer.OrdinalIgnoreCase)
            {
                ["WALCL"] = walcl,
                ["WTREGEN"] = wtregen,
                ["RRPONTSYD"] = rrp,
                ["ECBASSETSW"] = ecb,
                ["JPNASSETS"] = boj,
                ["DEXUSEU"] = eurusd,
                ["DEXJPUS"] = usdjpy,
                ["SP500"] = sp500
            },
            DtsTga = dts
        };
    }

    [Fact]
    public void ParseFredObservations_HandlesDotsAndDuplicates()
    {
        var payload = new FredResponse
        {
            Observations = new List<FredObservation>
            {
                new() { Date = "2026-11-20", Value = "7000.5" },
                new() { Date = "2026-11-21", Value = "." },
                new() { Date = "2026-11-19", Value = "6990.0" },
                new() { Date = "2026-11-20", Value = "7001.0" }
            }
        };

        var parsed = DataFetcher.ParseFredObservations(payload);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(6990.0, parsed[new DateOnly(2026, 11, 19)], 6);
        Assert.Equal(7001.0, parsed[new DateOnly(2026, 11, 20)], 6);
    }

    [Fact]
    public void ParseDtsOperatingCashBalance_SupportsPreAndPostApril2022Schemas()
    {
        var records = new List<DtsRecord>
        {
            new()
            {
                RecordDate = "2022-04-01",
                AccountType = "Treasury General Account (TGA)",
                OpenTodayBal = "651523",
                CloseTodayBal = "567423"
            },
            new()
            {
                RecordDate = "2026-11-25",
                AccountType = "Treasury General Account (TGA) Opening Balance",
                OpenTodayBal = "958390",
                CloseTodayBal = "null"
            },
            new()
            {
                RecordDate = "2026-11-25",
                AccountType = "Treasury General Account (TGA) Closing Balance",
                OpenTodayBal = "923563",
                CloseTodayBal = "null"
            }
        };

        var parsed = DataFetcher.ParseDtsOperatingCashBalance(records);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(567.423, parsed[new DateOnly(2022, 4, 1)], 6);
        Assert.Equal(923.563, parsed[new DateOnly(2026, 11, 25)], 6);
    }

    [Fact]
    public void AlignAndComputeHistory_MixedFrequenciesNoBfillAndExactUnitConversions()
    {
        var asOf = new DateOnly(2026, 11, 29);
        var raw = new FetchedMarketData
        {
            AsOfDate = asOf,
            FredSeries = new Dictionary<string, SortedDictionary<DateOnly, double>>(StringComparer.OrdinalIgnoreCase)
            {
                ["WALCL"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 19)] = 7_000_000.0,
                    [new DateOnly(2026, 11, 26)] = 7_100_000.0
                },
                ["WTREGEN"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 19)] = 800_000.0
                },
                ["RRPONTSYD"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 15)] = 200.0,
                    [new DateOnly(2026, 11, 28)] = 250.0
                },
                ["ECBASSETSW"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 18)] = 6_000_000.0
                },
                ["JPNASSETS"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 18)] = 7_500_000.0
                },
                ["DEXUSEU"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 18)] = 1.10
                },
                ["DEXJPUS"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 18)] = 150.0
                },
                ["SP500"] = new SortedDictionary<DateOnly, double>
                {
                    [new DateOnly(2026, 11, 27)] = 6000.0
                }
            },
            DtsTga = new SortedDictionary<DateOnly, double>
            {
                [new DateOnly(2026, 11, 25)] = 850.0
            }
        };

        var (history, mode, _, _) = LiquidityModel.AlignAndComputeHistory(raw, historyDays: 30, bufferDays: 0);
        Assert.Equal("G3_GLOBAL", mode);
        Assert.Equal(new DateOnly(2026, 11, 19), history[0].Date);
        Assert.Equal(7000.0, history[0].FedB, 6);
        Assert.Equal(800.0, history[0].TgaB, 6);

        var last = history[^1];
        Assert.Equal(asOf, last.Date);
        Assert.Equal(7100.0 - 850.0 - 250.0, last.UsNlB, 6);
        Assert.Equal(6000.0 * 1.10, last.EcbUsdB!.Value, 6);
        Assert.Equal((7_500_000.0 * 0.1) / 150.0, last.BojUsdB!.Value, 6);
        Assert.Equal(6000.0 + 6600.0 + 5000.0, last.GlpB, 6);
    }

    [Fact]
    public void AlignAndComputeHistory_FallsBackToWtregenWhenDtsStale()
    {
        var raw = BuildSyntheticRaw(days: 120, tgaLevel: 777.0, dtsStaleDays: 14);
        var (history, _, _, warnings) = LiquidityModel.AlignAndComputeHistory(raw, historyDays: 120, bufferDays: 45);
        Assert.Equal(777.0, history[^1].TgaB, 6);
        Assert.Contains(warnings, w => w.Contains("WTREGEN fallback", StringComparison.Ordinal));
    }

    [Fact]
    public void RunLiquidityModel_DegradesGracefullyToUsOnlyWhenG3Missing()
    {
        var raw = BuildSyntheticRaw(days: 120, includeG3: false);
        var result = LiquidityModel.RunLiquidityModel(raw, forecastDays: 45, historyDays: 120);
        Assert.Equal("US_ONLY", result.Metrics.Mode);
        Assert.Equal(result.Metrics.UsNlCurrentB, result.Metrics.GlpCurrentB, 6);
        Assert.Null(result.Metrics.EcbUsdCurrentB);
        Assert.Contains(result.Metrics.Warnings, w => w.Contains("US Net Liquidity Only", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputeNetTreasuryIssuance_PreservesReopeningsDeductsSomaAndImputes()
    {
        var asOf = new DateOnly(2026, 11, 29);
        var announced = new List<TreasuryAuctionEvent>
        {
            new("912797AA1", "Bill", "13-Week", new DateOnly(2026, 11, 26), new DateOnly(2027, 2, 25), 90.0, null, null),
            new("912797BB2", "Bill", "4-Week", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 29), 100.0, null, null)
        };
        var upcoming = new List<TreasuryAuctionEvent>
        {
            new("912797BB2", "Bill", "4-Week", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 29), 100.0, null, null),
            new("912797CC3", "Bill", "13-Week", new DateOnly(2026, 12, 10), new DateOnly(2027, 3, 11), null, null, null)
        };
        var maturing = new List<TreasuryAuctionEvent>
        {
            new("912797TC1", "Bill", "26-Week", new DateOnly(2026, 6, 25), new DateOnly(2026, 12, 24), 77.0, 82.0, 5.0, true),
            new("912797TC1", "Bill", "13-Week", new DateOnly(2026, 9, 24), new DateOnly(2026, 12, 24), 92.0, 98.0, 6.0, true)
        };

        var netIss = LiquidityModel.ComputeNetTreasuryIssuance(asOf, 45, upcoming, announced, maturing);
        Assert.Equal(100.0, netIss[new DateOnly(2026, 12, 1)], 6);
        Assert.Equal(90.0, netIss[new DateOnly(2026, 12, 10)], 6);
        Assert.Equal(-169.0, netIss[new DateOnly(2026, 12, 24)], 6);
    }

    [Fact]
    public void ResolveQraTgaTarget_AutoMedianAndManualOverride()
    {
        var vals = Enumerable.Repeat(400.0, 10)
            .Concat(Enumerable.Range(0, 90).Select(i => 700.0 + (200.0 * i / 89.0)))
            .ToArray();

        var (autoVal, autoMode) = LiquidityModel.ResolveQraTgaTarget(vals, "auto");
        Assert.Equal("auto", autoMode);
        Assert.Equal(800.0, autoVal, 6);

        var (manualVal, manualMode) = LiquidityModel.ResolveQraTgaTarget(vals, "925");
        Assert.Equal("manual", manualMode);
        Assert.Equal(925.0, manualVal, 6);
    }

    [Fact]
    public void ForecastLiquidity_GuaranteesContinuityFloorsAndMonotonicUncertainty()
    {
        var raw = BuildSyntheticRaw(days: 220, rrpStart: 200.0, rrpSlope: -4.0, tgaLevel: 68.0);
        var (history, mode, _, _) = LiquidityModel.AlignAndComputeHistory(raw, historyDays: 220);
        var asOf = history[^1].Date;

        var netIss = new Dictionary<DateOnly, double>();
        for (int h = 1; h <= 45; h++)
        {
            netIss[asOf.AddDays(h)] = -200.0;
        }

        var (fc, _, _) = LiquidityModel.ForecastLiquidity(
            history: history,
            netIssuanceB: netIss,
            forecastDays: 45,
            qraTargetEnv: "55",
            mode: mode);

        Assert.Equal(46, fc.Count);
        Assert.Equal(history[^1].GlpB, fc[0].GlpB, 6);
        Assert.Equal(fc[0].GlpB, fc[0].GlpLowerB, 6);
        Assert.Equal(fc[0].GlpB, fc[0].GlpUpperB, 6);

        Assert.All(fc, p =>
        {
            Assert.True(p.RrpB >= 0.0);
            Assert.True(p.TgaB >= 50.0);
        });

        double prevWidth = 0.0;
        for (int i = 1; i < fc.Count; i++)
        {
            double width = fc[i].GlpUpperB - fc[i].GlpLowerB;
            Assert.True(width > prevWidth);
            prevWidth = width;
        }
    }

    [Fact]
    public void ChartBuilder_RendersValidPngInBothModes()
    {
        byte[] pngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        var rawG3 = BuildSyntheticRaw(days: 200, includeG3: true, includeSp500: true);
        var resG3 = LiquidityModel.RunLiquidityModel(rawG3, forecastDays: 45, historyDays: 200);
        var pngG3 = ChartBuilder.BuildLiquidityChart(resG3, lookbackDays: 180);
        Assert.Equal(pngMagic, pngG3.Take(8).ToArray());
        Assert.True(pngG3.Length > 10_000);

        var rawUs = BuildSyntheticRaw(days: 200, includeG3: false, includeSp500: false);
        var resUs = LiquidityModel.RunLiquidityModel(rawUs, forecastDays: 45, historyDays: 200);
        var pngUs = ChartBuilder.BuildLiquidityChart(resUs, lookbackDays: 180);
        Assert.Equal(pngMagic, pngUs.Take(8).ToArray());
        Assert.True(pngUs.Length > 10_000);
    }

    [Fact]
    public void TelegramNotifier_EscapesMarkdownV2AndEnforcesCaptionLimit()
    {
        var escaped = TelegramNotifier.EscapeMdV2("GLP +1.25% (-$100B) [G3]!");
        Assert.Equal(@"GLP \+1\.25% \(\-$100B\) \[G3\]\!", escaped);

        var raw = BuildSyntheticRaw(days: 200, includeG3: true, includeSp500: true);
        raw.Warnings.Add("Very long warning " + new string('x', 1200));
        var result = LiquidityModel.RunLiquidityModel(raw, forecastDays: 45, historyDays: 200);
        var caption = TelegramNotifier.FormatTelegramCaption(result.Metrics, forecastDays: 45);
        Assert.True(caption.Length <= TelegramNotifier.CaptionLimit);
        Assert.Contains("Liquidity Monitor", caption, StringComparison.Ordinal);
    }
}
