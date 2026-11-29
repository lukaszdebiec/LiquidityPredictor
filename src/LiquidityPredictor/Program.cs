using System.Text.Json;
using LiquidityPredictor.Json;
using LiquidityPredictor.Models;
using LiquidityPredictor.Services;

var builder = WebApplication.CreateSlimBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
});

builder.Services.AddSingleton(_ =>
{
    var client = new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LiquidityPredictorNetAOT/1.0");
    return client;
});
builder.Services.AddSingleton<DataFetcher>();
builder.Services.AddSingleton<LiquidityPipeline>();

// Cloud Run injects PORT (default 8080).
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

var app = builder.Build();

// Support CLI dry-run / one-shot execution: `dotnet run -- --dry-run` or `--run`
bool cliDryRun = args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);
bool cliRun = args.Contains("--run", StringComparer.OrdinalIgnoreCase);
if (cliDryRun || cliRun)
{
    LoadLocalDotEnv(".env");
    using var scope = app.Services.CreateScope();
    var pipeline = scope.ServiceProvider.GetRequiredService<LiquidityPipeline>();
    var summary = await pipeline.RunAsync(cliDryRun ? true : null);
    Console.WriteLine(JsonSerializer.Serialize(summary, AppJsonContext.Default.PipelineSummary));
    return;
}

app.MapGet("/health", () =>
    Results.Json(new HealthResponse("ok", "dotnet9-aot"), AppJsonContext.Default.HealthResponse));

async Task<IResult> HandleTrigger(HttpContext ctx, LiquidityPipeline pipeline, ILogger<Program> logger)
{
    try
    {
        bool? queryDryRun = null;
        if (ctx.Request.Query.TryGetValue("dry_run", out var rawFlag))
        {
            queryDryRun = LiquidityPipeline.ParseBool(rawFlag.ToString());
        }

        var summary = await pipeline.RunAsync(queryDryRun, ctx.RequestAborted);
        return Results.Json(summary, AppJsonContext.Default.PipelineSummary, statusCode: 200);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Liquidity pipeline execution failed: {Message}", ex.Message);
        return Results.Json(new ErrorResponse("error", ex.Message), AppJsonContext.Default.ErrorResponse, statusCode: 500);
    }
}

app.MapGet("/", HandleTrigger);
app.MapPost("/", HandleTrigger);

await app.RunAsync();

static void LoadLocalDotEnv(string path)
{
    if (!File.Exists(path))
    {
        return;
    }
    foreach (var rawLine in File.ReadAllLines(path))
    {
        var line = rawLine.Trim();
        if (string.IsNullOrEmpty(line) || line.StartsWith('#') || !line.Contains('='))
        {
            continue;
        }
        int eqIdx = line.IndexOf('=');
        string key = line[..eqIdx].Trim();
        string val = line[(eqIdx + 1)..].Trim().Trim('"').Trim('\'');
        if (!string.IsNullOrEmpty(key) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
        {
            Environment.SetEnvironmentVariable(key, val);
        }
    }
}
