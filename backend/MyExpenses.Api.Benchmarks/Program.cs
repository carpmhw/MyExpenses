using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MyExpenses.Api.Benchmarks;
using MyExpenses.Api.Data;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;

// 消費查詢量測入口：只在手動執行時建立隔離 SQLite 並量測，不屬於 dotnet test 的常規測試。
var arguments = args.Skip(1)
    .Chunk(2)
    .Where(pair => pair.Length == 2 && pair[0].StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(pair => pair[0][2..], pair => pair[1], StringComparer.Ordinal);
var command = args.FirstOrDefault();
var size = int.Parse(arguments.GetValueOrDefault("size", "10000"), CultureInfo.InvariantCulture);
var seed = int.Parse(arguments.GetValueOrDefault("seed", "20261220"), CultureInfo.InvariantCulture);
var workDirectory = Path.GetFullPath(arguments.GetValueOrDefault("work-dir", Path.Combine("artifacts", "consumption-benchmark")));
var databasePath = Path.Combine(workDirectory, $"consumption-{size}-{seed}.db");

if (command == "verify-seed")
{
    var first = Path.Combine(workDirectory, $"verify-a-{size}-{seed}.db");
    var second = Path.Combine(workDirectory, $"verify-b-{size}-{seed}.db");
    await ConsumptionDataSeeder.CreateAsync(first, size, seed);
    await ConsumptionDataSeeder.CreateAsync(second, size, seed);
    SqliteConnection.ClearAllPools();
    var firstHash = ConsumptionDataSeeder.ComputeContentHash(first);
    var secondHash = ConsumptionDataSeeder.ComputeContentHash(second);
    Console.WriteLine($"size={size} seed={seed}\nfirst ={firstHash}\nsecond={secondHash}");
    SqliteConnection.ClearAllPools();
    File.Delete(first);
    File.Delete(second);
    if (firstHash != secondHash)
    {
        Console.Error.WriteLine("相同種子重建結果不一致");
        return 1;
    }
    Console.WriteLine("相同種子重建結果一致");
    return 0;
}

if (command != "run")
{
    Console.Error.WriteLine("用法：run|verify-seed --size <筆數> [--seed <種子>] [--work-dir <目錄>] [--warmup 5] [--iterations 30] [--reuse true]");
    return 64;
}

var warmup = int.Parse(arguments.GetValueOrDefault("warmup", "5"), CultureInfo.InvariantCulture);
var iterations = int.Parse(arguments.GetValueOrDefault("iterations", "30"), CultureInfo.InvariantCulture);
if (arguments.GetValueOrDefault("reuse") != "true" || !File.Exists(databasePath))
    await ConsumptionDataSeeder.CreateAsync(databasePath, size, seed);
SqliteConnection.ClearAllPools();
var contentHash = ConsumptionDataSeeder.ComputeContentHash(databasePath);

var interceptor = new CommandCaptureInterceptor();
var timeZoneService = new TimeZoneService(Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions { Default = "Asia/Taipei" }));
var contextOptions = new DbContextOptionsBuilder<AppDbContext>()
    .UseSqlite($"Data Source={databasePath}")
    .AddInterceptors(interceptor);
EfCoreQueryWarningPolicy.Configure(contextOptions, isProduction: false);

int categoryId;
int fullPeriodTotal;
await using (var db = new AppDbContext(contextOptions.Options))
{
    categoryId = await db.Categories.Where(item => item.SystemCode == "bench-0").Select(item => item.Id).SingleAsync();
    var probe = new ConsumptionScenario("probe", ConsumptionDataSeeder.FirstDate, ConsumptionDataSeeder.LastDate, ConsumptionSource.All, null, null, 1);
    fullPeriodTotal = (await new BaselineConsumptionQuery(db, timeZoneService.TimeZoneId).QueryAsync(probe)).Total;
}

var periodStart = ConsumptionDataSeeder.FirstDate;
var periodEnd = ConsumptionDataSeeder.LastDate;
var scenarios = new[]
{
    new ConsumptionScenario("全期首頁", periodStart, periodEnd, ConsumptionSource.All, null, null, 1),
    new ConsumptionScenario("全期尾頁", periodStart, periodEnd, ConsumptionSource.All, null, null, Math.Max(1, (fullPeriodTotal + 19) / 20)),
    new ConsumptionScenario("單月首頁", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), ConsumptionSource.All, null, null, 1),
    new ConsumptionScenario("普通來源", periodStart, periodEnd, ConsumptionSource.Ordinary, null, null, 1),
    new ConsumptionScenario("信用卡來源", periodStart, periodEnd, ConsumptionSource.CreditCard, null, null, 1),
    new ConsumptionScenario("分類篩選", periodStart, periodEnd, ConsumptionSource.All, categoryId, null, 1, SemanticChange: true),
    new ConsumptionScenario("刷卡分類", periodStart, periodEnd, ConsumptionSource.CreditCard, categoryId, null, 1, SemanticChange: true),
    new ConsumptionScenario("關鍵字", periodStart, periodEnd, ConsumptionSource.All, null, "coffee", 1),
    new ConsumptionScenario("零命中", periodStart, periodEnd, ConsumptionSource.All, null, "不存在的關鍵字zz", 1),
};

var implementations = new (string Name, Func<AppDbContext, ConsumptionScenario, Task<ConsumptionQueryResponse>> Query)[]
{
    ("baseline", (db, scenario) => new BaselineConsumptionQuery(db, timeZoneService.TimeZoneId).QueryAsync(scenario)),
    ("candidate", (db, scenario) => new ConsumptionQueryService(db, timeZoneService).QueryAsync(
        scenario.StartDate, scenario.EndDate, scenario.SourceParameter, scenario.CategoryId, scenario.Search, scenario.Page, scenario.PageSize)),
};
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var report = new StringBuilder();
var raw = new List<object>();
var configuration =
#if DEBUG
    "Debug";
#else
    "Release";
#endif
report.AppendLine($"# 消費查詢量測結果（{size:N0} 筆）")
    .AppendLine()
    .AppendLine($"- 時間（UTC）：{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}")
    .AppendLine($"- 組態：{configuration}；GC：{(GCSettings.IsServerGC ? "Server" : "Workstation")}；Runtime：{RuntimeInformation.FrameworkDescription}")
    .AppendLine($"- OS：{RuntimeInformation.OSDescription}；CPU：{Environment.ProcessorCount} 執行緒 {ReadCpuModel()}")
    .AppendLine($"- 種子：{seed}；資料內容 SHA-256：{contentHash}；全期筆數：{fullPeriodTotal:N0}")
    .AppendLine($"- 暖機 {warmup} 次、交錯量測 {iterations} 次、頁長 20；耗時只含服務呼叫，配置量為本程序 GC 累計配置差")
    .AppendLine()
    .AppendLine("| 場景 | 實作 | 中位數 ms | P95 ms | 平均配置 KB | SQL 次數 | 中位數變化 | P95 變化 | 配置變化 |")
    .AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
var plans = new StringBuilder();
var semanticChanges = new StringBuilder();

foreach (var scenario in scenarios)
{
    var samples = implementations.ToDictionary(item => item.Name, _ => new List<(double Milliseconds, long Bytes, int Commands)>());
    string? expectedJson = null;
    var totals = new Dictionary<string, int>();
    for (var round = 0; round < warmup + iterations; round++)
    {
        // 奇偶輪交換執行順序，抵銷快取與 JIT 對先後順序的偏差。
        var order = round % 2 == 0 ? implementations : Enumerable.Reverse(implementations).ToArray();
        foreach (var (name, query) in order)
        {
            await using var db = new AppDbContext(contextOptions.Options);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            interceptor.Reset(capture: false);
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var stopwatch = Stopwatch.StartNew();
            var response = await query(db, scenario);
            stopwatch.Stop();
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            if (round < warmup)
            {
                totals[name] = response.Total;
                if (scenario.SemanticChange)
                    continue;
                // 刷卡分類上線後新增的欄位（coverage 的未分類涵蓋、刷卡項目的類別）不在原版契約內，比對前移除。
                var node = JsonSerializer.SerializeToNode(response, jsonOptions)!.AsObject();
                node.Remove("coverage");
                foreach (var item in node["items"]!.AsArray())
                {
                    if ((string?)item!["sourceType"] != "credit_card")
                        continue;
                    item["categoryId"] = null;
                    item["categoryName"] = null;
                    item["categorySystemCode"] = null;
                }
                var json = node.ToJsonString();
                expectedJson ??= json;
                if (json != expectedJson)
                {
                    var mismatchPath = Path.Combine(workDirectory, $"mismatch-{size}-{scenario.Name}-{name}.json");
                    await File.WriteAllTextAsync(mismatchPath, json);
                    await File.WriteAllTextAsync(Path.Combine(workDirectory, $"mismatch-{size}-{scenario.Name}-expected.json"), expectedJson);
                    Console.Error.WriteLine($"{scenario.Name} 的 {name} 結果與基準不一致：{mismatchPath}");
                    return 2;
                }
                continue;
            }
            samples[name].Add((stopwatch.Elapsed.TotalMilliseconds, allocated, interceptor.Count));
        }
    }

    var baseline = Summarize(samples["baseline"]);
    foreach (var (name, _) in implementations)
    {
        var stats = Summarize(samples[name]);
        var change = name == "baseline"
            ? "| — | — | — |"
            : $"| {Percent(stats.Median, baseline.Median)} | {Percent(stats.P95, baseline.P95)} | {Percent(stats.Bytes, baseline.Bytes)} |";
        report.AppendLine($"| {scenario.Name} | {name} | {stats.Median:F2} | {stats.P95:F2} | {stats.Bytes / 1024:N0} | {stats.Commands} {change}");
        raw.Add(new { scenario = scenario.Name, implementation = name, scenario.Page, samples = samples[name].Select(item => new { ms = item.Milliseconds, bytes = item.Bytes, sql = item.Commands }) });
    }

    if (scenario.SemanticChange)
        semanticChanges.AppendLine($"| {scenario.Name} | {scenario.SourceParameter} | {totals["baseline"]:N0} | {totals["candidate"]:N0} |");
    plans.AppendLine($"## {scenario.Name}");
    foreach (var (name, query) in implementations)
    {
        await using var db = new AppDbContext(contextOptions.Options);
        interceptor.Reset(capture: true);
        await query(db, scenario);
        plans.AppendLine().AppendLine($"### {name}（{interceptor.Captured.Count} 次 SQL）");
        foreach (var captured in interceptor.Captured)
            plans.AppendLine().AppendLine("```sql").AppendLine(captured.Sql).AppendLine("```").AppendLine(ExplainQueryPlan(databasePath, captured));
    }
    Console.WriteLine($"完成：{scenario.Name}");
}

var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
var reportPath = Path.Combine(workDirectory, $"results-{size}-{stamp}.md");
if (semanticChanges.Length > 0)
{
    report.AppendLine()
        .AppendLine("## 語意改變的場景（只量測耗時，不逐欄比對）")
        .AppendLine()
        .AppendLine("| 場景 | source | baseline 總筆數 | candidate 總筆數 |")
        .AppendLine("| --- | --- | ---: | ---: |")
        .Append(semanticChanges);
}
await File.WriteAllTextAsync(reportPath, report + "\n# 查詢計畫\n\n" + plans);
await File.WriteAllTextAsync(Path.ChangeExtension(reportPath, ".json"), JsonSerializer.Serialize(raw, jsonOptions));
Console.WriteLine(report);
Console.WriteLine($"完整結果：{reportPath}");
return 0;

/// <summary>計算中位數、最近秩 P95、平均配置量與 SQL 次數（取最大值，以揭露少數輪次的額外查詢）。</summary>
static (double Median, double P95, double Bytes, int Commands) Summarize(List<(double Milliseconds, long Bytes, int Commands)> samples)
{
    var times = samples.Select(item => item.Milliseconds).Order().ToArray();
    var median = times.Length % 2 == 1 ? times[times.Length / 2] : (times[times.Length / 2 - 1] + times[times.Length / 2]) / 2;
    var p95 = times[(int)Math.Ceiling(times.Length * 0.95) - 1];
    return (median, p95, samples.Average(item => (double)item.Bytes), samples.Max(item => item.Commands));
}

/// <summary>以基準為分母呈現相對變化，負值代表下降。</summary>
static string Percent(double value, double baseline)
    => baseline == 0 ? "—" : $"{(value - baseline) / baseline:+0.0%;-0.0%;0.0%}";

/// <summary>以原始 SQL 與相同參數執行 EXPLAIN QUERY PLAN，回傳縮排後的計畫文字。</summary>
static string ExplainQueryPlan(string databasePath, CapturedCommand captured)
{
    using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
    connection.Open();
    using var command = connection.CreateCommand();
    command.CommandText = "EXPLAIN QUERY PLAN " + captured.Sql;
    foreach (var (name, value) in captured.Parameters)
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    using var reader = command.ExecuteReader();
    var depth = new Dictionary<long, int> { [0] = 0 };
    var lines = new StringBuilder("```text\n");
    while (reader.Read())
    {
        var level = depth.GetValueOrDefault(reader.GetInt64(1)) + 1;
        depth[reader.GetInt64(0)] = level;
        lines.Append(new string(' ', (level - 1) * 2)).AppendLine(reader.GetString(3));
    }
    return lines.Append("```").ToString();
}

/// <summary>讀取 Linux CPU 型號供環境紀錄；其他平台回傳空字串。</summary>
static string ReadCpuModel()
    => File.Exists("/proc/cpuinfo")
        ? File.ReadLines("/proc/cpuinfo").FirstOrDefault(line => line.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? ""
        : "";

/// <summary>計算單次服務呼叫送出的 SQL 次數，必要時保存 SQL 與參數供查詢計畫分析。</summary>
sealed class CommandCaptureInterceptor : DbCommandInterceptor
{
    private bool _capture;

    /// <summary>目前量測區間內送出的 SQL 次數。</summary>
    public int Count { get; private set; }

    /// <summary>開啟擷取時保存的 SQL 與參數。</summary>
    public List<CapturedCommand> Captured { get; } = [];

    /// <summary>重設計數與擷取內容，並決定是否保存 SQL 文字。</summary>
    public void Reset(bool capture)
    {
        Count = 0;
        Captured.Clear();
        _capture = capture;
    }

    /// <summary>非同步讀取前記錄一次 SQL。</summary>
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    /// <summary>同步讀取前記錄一次 SQL。</summary>
    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    /// <summary>累計次數並依設定保存 SQL 與參數值；同步與非同步讀取共用。</summary>
    private void Record(DbCommand command)
    {
        Count++;
        if (_capture)
            Captured.Add(new CapturedCommand(command.CommandText, command.Parameters.Cast<DbParameter>().Select(item => (item.ParameterName, item.Value)).ToList()));
    }
}

/// <summary>擷取到的 SQL 文字與參數。</summary>
sealed record CapturedCommand(string Sql, List<(string Name, object? Value)> Parameters);
