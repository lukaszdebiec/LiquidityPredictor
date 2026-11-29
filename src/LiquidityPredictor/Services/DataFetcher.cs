using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LiquidityPredictor.Json;
using LiquidityPredictor.Models;

namespace LiquidityPredictor.Services;

public sealed class DataFetcher
{
    public const string FredBaseUrl = "https://api.stlouisfed.org/fred/series/observations";
    public const string FiscalDataBaseUrl = "https://api.fiscaldata.treasury.gov/services/api/fiscal_service";
    public const string TreasuryDirectBaseUrl = "https://www.treasurydirect.gov/TA_WS/securities";

    public static readonly string[] FredSeriesIds =
    {
        "WALCL",
        "WTREGEN",
        "RRPONTSYD",
        "ECBASSETSW",
        "JPNASSETS",
        "DEXUSEU",
        "DEXJPUS",
        "SP500"
    };

    private static readonly TimeSpan[] RetryBackoffs =
    {
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromMilliseconds(1500)
    };

    private readonly HttpClient _httpClient;

    public DataFetcher(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public static double? ParseDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var trimmed = raw.Trim();
        if (trimmed is "." or "null" or "NULL" or "none" or "None" or "nan" or "NaN" or "N/A")
        {
            return null;
        }
        var normalized = trimmed.Replace(",", "", StringComparison.Ordinal);
        if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var val)
            && !double.IsNaN(val) && !double.IsInfinity(val))
        {
            return val;
        }
        return null;
    }

    public static DateOnly? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var trimmed = raw.Trim();
        if (trimmed.Length < 10)
        {
            return null;
        }
        var prefix = trimmed[..10];
        if (DateOnly.TryParseExact(prefix, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return dt;
        }
        return null;
    }

    private static double? UsdToBillions(string? raw)
    {
        var val = ParseDouble(raw);
        return val.HasValue ? val.Value / 1e9 : null;
    }

    private static bool ParseReopening(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }
        return raw.Trim().ToLowerInvariant() is "yes" or "true" or "1" or "y";
    }

    public static SortedDictionary<DateOnly, double> ParseFredObservations(FredResponse? payload)
    {
        var result = new SortedDictionary<DateOnly, double>();
        if (payload?.Observations is null)
        {
            return result;
        }

        foreach (var row in payload.Observations)
        {
            var dt = ParseDate(row.Date);
            var val = ParseDouble(row.Value);
            if (dt.HasValue && val.HasValue)
            {
                result[dt.Value] = val.Value;
            }
        }
        return result;
    }

    public static SortedDictionary<DateOnly, double> ParseDtsOperatingCashBalance(IEnumerable<DtsRecord>? records)
    {
        var selected = new Dictionary<DateOnly, (int Priority, double ValueB)>();
        if (records is null)
        {
            return new SortedDictionary<DateOnly, double>();
        }

        foreach (var row in records)
        {
            var dt = ParseDate(row.RecordDate);
            if (!dt.HasValue)
            {
                continue;
            }
            var acct = (row.AccountType ?? string.Empty).Trim();
            double? rawVal;
            int priority;

            if (acct == "Treasury General Account (TGA) Closing Balance")
            {
                rawVal = ParseDouble(row.OpenTodayBal) ?? ParseDouble(row.CloseTodayBal);
                priority = 2;
            }
            else if (acct is "Treasury General Account (TGA)" or "Federal Reserve Account")
            {
                rawVal = ParseDouble(row.CloseTodayBal) ?? ParseDouble(row.OpenTodayBal);
                priority = 1;
            }
            else
            {
                continue;
            }

            if (!rawVal.HasValue)
            {
                continue;
            }

            if (!selected.TryGetValue(dt.Value, out var prev) || priority >= prev.Priority)
            {
                selected[dt.Value] = (priority, rawVal.Value / 1000.0);
            }
        }

        var sorted = new SortedDictionary<DateOnly, double>();
        foreach (var kv in selected)
        {
            sorted[kv.Key] = kv.Value.ValueB;
        }
        return sorted;
    }

    public static List<TreasuryAuctionEvent> ParseTreasuryDirectEvents(IEnumerable<TreasuryDirectRecord>? records)
    {
        var events = new List<TreasuryAuctionEvent>();
        if (records is null)
        {
            return events;
        }

        foreach (var row in records)
        {
            events.Add(new TreasuryAuctionEvent(
                Cusip: (row.Cusip ?? string.Empty).Trim(),
                SecurityType: (row.SecurityType ?? string.Empty).Trim(),
                SecurityTerm: (row.SecurityTerm ?? string.Empty).Trim(),
                IssueDate: ParseDate(row.IssueDate),
                MaturityDate: ParseDate(row.MaturityDate),
                OfferingAmountB: UsdToBillions(row.OfferingAmount),
                TotalAcceptedB: UsdToBillions(row.TotalAccepted),
                SomaAcceptedB: UsdToBillions(row.SomaAccepted),
                Reopening: ParseReopening(row.Reopening)
            ));
        }
        return events;
    }

    public static List<TreasuryAuctionEvent> ParseFiscalDataAuctions(IEnumerable<FiscalAuctionRecord>? records)
    {
        var events = new List<TreasuryAuctionEvent>();
        if (records is null)
        {
            return events;
        }

        foreach (var row in records)
        {
            events.Add(new TreasuryAuctionEvent(
                Cusip: (row.Cusip ?? string.Empty).Trim(),
                SecurityType: (row.SecurityType ?? string.Empty).Trim(),
                SecurityTerm: (row.SecurityTerm ?? string.Empty).Trim(),
                IssueDate: ParseDate(row.IssueDate),
                MaturityDate: ParseDate(row.MaturityDate),
                OfferingAmountB: UsdToBillions(row.OfferingAmt),
                TotalAcceptedB: UsdToBillions(row.TotalAccepted),
                SomaAcceptedB: UsdToBillions(row.SomaAccepted),
                Reopening: ParseReopening(row.Reopening)
            ));
        }
        return events;
    }

    private static bool IsTransientStatus(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private async Task<T?> GetJsonWithRetryAsync<T>(
        string url,
        JsonTypeInfo<T> typeInfo,
        CancellationToken ct)
    {
        var maxAttempts = 1 + RetryBackoffs.Length;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                using var response = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
                if (IsTransientStatus(response.StatusCode) && attempt < maxAttempts - 1)
                {
                    await Task.Delay(RetryBackoffs[attempt], ct).ConfigureAwait(false);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                return await JsonSerializer.DeserializeAsync(stream, typeInfo, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpRequestException ex) when (attempt < maxAttempts - 1 && (ex.StatusCode is null || IsTransientStatus(ex.StatusCode.Value)))
            {
                await Task.Delay(RetryBackoffs[attempt], ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (attempt < maxAttempts - 1 && !ct.IsCancellationRequested)
            {
                await Task.Delay(RetryBackoffs[attempt], ct).ConfigureAwait(false);
            }
        }
        throw new HttpRequestException($"Failed request after {maxAttempts} attempts: {url}");
    }

    public async Task<SortedDictionary<DateOnly, double>> FetchFredSeriesAsync(
        string seriesId,
        string apiKey,
        string startDate,
        CancellationToken ct)
    {
        var url = $"{FredBaseUrl}?series_id={Uri.EscapeDataString(seriesId)}" +
                  $"&api_key={Uri.EscapeDataString(apiKey)}" +
                  $"&file_type=json&observation_start={Uri.EscapeDataString(startDate)}";
        var payload = await GetJsonWithRetryAsync(url, AppJsonContext.Default.FredResponse, ct).ConfigureAwait(false);
        return ParseFredObservations(payload);
    }

    public async Task<SortedDictionary<DateOnly, double>> FetchDtsTgaAsync(string startDate, CancellationToken ct)
    {
        var allRecords = new List<DtsRecord>();
        int page = 1;

        while (true)
        {
            var url = $"{FiscalDataBaseUrl}/v1/accounting/dts/operating_cash_balance" +
                      $"?filter=record_date:gte:{Uri.EscapeDataString(startDate)}" +
                      "&fields=record_date,account_type,open_today_bal,close_today_bal" +
                      $"&sort=record_date&page[size]=10000&page[number]={page}";

            var payload = await GetJsonWithRetryAsync(url, AppJsonContext.Default.DtsResponse, ct).ConfigureAwait(false);
            if (payload?.Data is null || payload.Data.Count == 0)
            {
                break;
            }
            allRecords.AddRange(payload.Data);
            var totalPages = Math.Max(1, payload.Meta?.TotalPages ?? 1);
            if (page >= totalPages)
            {
                break;
            }
            page++;
        }

        return ParseDtsOperatingCashBalance(allRecords);
    }

    private async Task<List<FiscalAuctionRecord>> FetchFiscalAuctionsPaginatedAsync(
        string endpoint,
        string queryParams,
        int maxPages,
        CancellationToken ct)
    {
        var rows = new List<FiscalAuctionRecord>();
        for (int page = 1; page <= maxPages; page++)
        {
            var url = $"{FiscalDataBaseUrl}{endpoint}?{queryParams}&page[size]=1000&page[number]={page}";
            var payload = await GetJsonWithRetryAsync(url, AppJsonContext.Default.FiscalAuctionsResponse, ct).ConfigureAwait(false);
            if (payload?.Data is null || payload.Data.Count == 0)
            {
                break;
            }
            rows.AddRange(payload.Data);
            var totalPages = Math.Max(1, payload.Meta?.TotalPages ?? 1);
            if (page >= totalPages)
            {
                break;
            }
        }
        return rows;
    }

    public async Task<(
        List<TreasuryAuctionEvent> Upcoming,
        List<TreasuryAuctionEvent> Announced,
        List<TreasuryAuctionEvent> Maturing,
        List<string> Warnings)> FetchTreasuryScheduleAsync(
        DateOnly asOfDate,
        int forecastDays,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        var startStr = asOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var endStr = asOfDate.AddDays(forecastDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var upcoming = new List<TreasuryAuctionEvent>();
        var announced = new List<TreasuryAuctionEvent>();
        var maturing = new List<TreasuryAuctionEvent>();
        bool tdFailed = false;

        var upcomingTask = Task.Run(async () =>
        {
            try
            {
                var rows = await GetJsonWithRetryAsync(
                    $"{TreasuryDirectBaseUrl}/upcoming?format=json",
                    AppJsonContext.Default.ListTreasuryDirectRecord,
                    ct).ConfigureAwait(false);
                return ParseTreasuryDirectEvents(rows);
            }
            catch
            {
                tdFailed = true;
                return new List<TreasuryAuctionEvent>();
            }
        }, ct);

        var announcedTask = Task.Run(async () =>
        {
            try
            {
                var rows = await GetJsonWithRetryAsync(
                    $"{TreasuryDirectBaseUrl}/announced?format=json",
                    AppJsonContext.Default.ListTreasuryDirectRecord,
                    ct).ConfigureAwait(false);
                return ParseTreasuryDirectEvents(rows);
            }
            catch
            {
                tdFailed = true;
                return new List<TreasuryAuctionEvent>();
            }
        }, ct);

        var tdMatTask = Task.Run(async () =>
        {
            try
            {
                var rows = await GetJsonWithRetryAsync(
                    $"{TreasuryDirectBaseUrl}/search?maturityDate={startStr},{endStr}&format=json",
                    AppJsonContext.Default.ListTreasuryDirectRecord,
                    ct).ConfigureAwait(false);
                return ParseTreasuryDirectEvents(rows);
            }
            catch
            {
                tdFailed = true;
                return new List<TreasuryAuctionEvent>();
            }
        }, ct);

        var fdMatTask = Task.Run(async () =>
        {
            try
            {
                var q = $"filter=maturity_date:gte:{startStr},maturity_date:lte:{endStr}" +
                        "&fields=cusip,security_type,security_term,issue_date,maturity_date,offering_amt,total_accepted,soma_accepted,reopening";
                var rows = await FetchFiscalAuctionsPaginatedAsync("/v1/accounting/od/auctions_query", q, 3, ct).ConfigureAwait(false);
                return (Ok: true, Events: ParseFiscalDataAuctions(rows));
            }
            catch
            {
                return (Ok: false, Events: new List<TreasuryAuctionEvent>());
            }
        }, ct);

        await Task.WhenAll(upcomingTask, announcedTask, tdMatTask, fdMatTask).ConfigureAwait(false);

        upcoming.AddRange(upcomingTask.Result);
        announced.AddRange(announcedTask.Result);
        maturing.AddRange(tdMatTask.Result);
        maturing.AddRange(fdMatTask.Result.Events);

        if (!fdMatTask.Result.Ok && tdFailed)
        {
            warnings.Add("Treasury maturing schedule unavailable");
        }

        if (tdFailed && upcoming.Count == 0)
        {
            try
            {
                var rows = await FetchFiscalAuctionsPaginatedAsync(
                    "/v1/accounting/od/upcoming_auctions",
                    "sort=-issue_date",
                    1,
                    ct).ConfigureAwait(false);
                upcoming.AddRange(ParseFiscalDataAuctions(rows));
                if (upcoming.Count > 0)
                {
                    warnings.Add("Using Fiscal Data fallback for upcoming auctions");
                }
            }
            catch
            {
                warnings.Add("Treasury auction schedule unavailable; using seasonal TGA model");
            }
        }

        return (upcoming, announced, maturing, warnings);
    }

    public async Task<FetchedMarketData> FetchAllDataAsync(
        string fredApiKey,
        DateOnly? asOfDate = null,
        int historyDays = 1095,
        int bufferDays = 45,
        int forecastDays = 45,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fredApiKey))
        {
            throw new ArgumentException("FRED_API_KEY is required.", nameof(fredApiKey));
        }

        var asOf = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var startStr = asOf.AddDays(-(historyDays + bufferDays)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var data = new FetchedMarketData { AsOfDate = asOf };

        var fredTasks = FredSeriesIds.ToDictionary(
            sid => sid,
            sid => Task.Run(async () =>
            {
                try
                {
                    var s = await FetchFredSeriesAsync(sid, fredApiKey, startStr, ct).ConfigureAwait(false);
                    return (Ok: true, Series: s);
                }
                catch
                {
                    return (Ok: false, Series: new SortedDictionary<DateOnly, double>());
                }
            }, ct));

        var dtsTask = Task.Run(async () =>
        {
            try
            {
                var s = await FetchDtsTgaAsync(startStr, ct).ConfigureAwait(false);
                return (Ok: true, Series: s);
            }
            catch
            {
                return (Ok: false, Series: new SortedDictionary<DateOnly, double>());
            }
        }, ct);

        var schedTask = FetchTreasuryScheduleAsync(asOf, forecastDays, ct);

        await Task.WhenAll(
            fredTasks.Values.Cast<Task>()
                .Append(dtsTask)
                .Append(schedTask)).ConfigureAwait(false);

        foreach (var (sid, task) in fredTasks)
        {
            var res = task.Result;
            data.FredSeries[sid] = res.Series;
            if (!res.Ok)
            {
                data.Warnings.Add($"FRED {sid} unavailable");
            }
        }

        var dtsRes = dtsTask.Result;
        foreach (var kv in dtsRes.Series)
        {
            data.DtsTga[kv.Key] = kv.Value;
        }
        if (!dtsRes.Ok)
        {
            data.Warnings.Add("DTS TGA unavailable; using FRED WTREGEN fallback");
        }

        var schedRes = schedTask.Result;
        data.UpcomingAuctions.AddRange(schedRes.Upcoming);
        data.AnnouncedAuctions.AddRange(schedRes.Announced);
        data.MaturingSecurities.AddRange(schedRes.Maturing);
        data.Warnings.AddRange(schedRes.Warnings);

        if (!data.FredSeries.TryGetValue("WALCL", out var walcl) || walcl.Count == 0)
        {
            throw new InvalidOperationException("Critical FRED series WALCL returned no data.");
        }
        if (!data.FredSeries.TryGetValue("RRPONTSYD", out var rrp) || rrp.Count == 0)
        {
            throw new InvalidOperationException("Critical FRED series RRPONTSYD returned no data.");
        }
        bool hasWtregen = data.FredSeries.TryGetValue("WTREGEN", out var wtregen) && wtregen.Count > 0;
        if (data.DtsTga.Count == 0 && !hasWtregen)
        {
            throw new InvalidOperationException("Critical TGA data unavailable from both DTS and FRED WTREGEN.");
        }

        return data;
    }
}
