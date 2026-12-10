using System.Text.Json;
using MyExpenses.Api.Models;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Models;

public sealed class PeriodSummaryContentSerializationTests
{
    private const decimal Precise = 12345.678901m;

    /// <summary>驗證年報全部區塊序列化往返後內容與 decimal 精度不變。</summary>
    [Fact]
    public void AnnualContent_RoundTripsWithoutLosingDecimalPrecision()
    {
        var amounts = new PeriodSummaryIncomeExpense(Precise, 0.000001m, 12345.678900m);
        var snapshot = new PeriodSummarySnapshotValue(7, new DateOnly(2026, 11, 28), Precise, NetWorthBasis.AssetsMinusLiabilities, 0.123456m, 12345.555445m);
        var content = new PeriodSummaryContent
        {
            IncomeExpense = amounts,
            DifferenceFromPreviousMonth = amounts,
            TopCategories = [new PeriodSummaryCategory(3, "餐飲", Precise, 33.333333333333m, 0.000001m)],
            CreditCard = new PeriodSummaryCreditCard(
                Precise,
                [new PeriodSummaryCardAmount(2, "測試銀行", "1234", Precise)]),
            Installments = new PeriodSummaryInstallments(Precise, 0.678901m, 12345m, Precise),
            NetWorth = new PeriodSummaryNetWorth(
                new PeriodSummaryNetWorthPoint(snapshot),
                new PeriodSummaryNetWorthPoint(snapshot),
                new PeriodSummaryNetWorthAmounts(-Precise, 0.000001m, -12345.678902m)),
            Investment = new PeriodSummaryInvestment(-Precise, Precise),
            Annual = new PeriodSummaryAnnual(
                Enumerable.Range(1, 12)
                    .Select(month => new PeriodSummaryMonthTotals(month, Precise, 0.000001m))
                    .ToList(),
                new StockPerformanceMetric(0.125d),
                new StockPerformanceMetric(null, StockPerformanceUnavailableReason.NoConvergence),
                new PeriodSummaryMonthlyReportDifference(Precise, -0.000001m)),
        };

        var json = JsonSerializer.Serialize(content, PeriodSummaryContent.JsonOptions);
        var restored = JsonSerializer.Deserialize<PeriodSummaryContent>(json, PeriodSummaryContent.JsonOptions)!;

        Assert.Equal(1, restored.SchemaVersion);
        Assert.Equal(Precise, restored.IncomeExpense.Income);
        Assert.Equal(Precise, restored.NetWorth.End.Snapshot!.NetWorth);
        Assert.Equal(12, restored.Annual!.Months.Count);
        // record 的集合成員只比較參考，改以重新序列化比對整份文件。
        Assert.Equal(json, JsonSerializer.Serialize(restored, PeriodSummaryContent.JsonOptions));
        Assert.Contains("12345.678901", json);
        Assert.Contains("\"unavailableReason\":\"NoConvergence\"", json);
    }

    /// <summary>驗證兩端淨資產基準不同時，各自基準與差額不可用原因在快照刪除後仍可由文件得知。</summary>
    [Fact]
    public void IncompatibleNetWorthBasis_RoundTripsBothBasesAndReason()
    {
        var date = new DateOnly(2026, 11, 30);
        var netWorth = new PeriodSummaryNetWorth(
            new PeriodSummaryNetWorthPoint(
                new PeriodSummarySnapshotValue(1, date.AddMonths(-1), 100m, NetWorthBasis.AssetsOnly, 60m, 40m)),
            new PeriodSummaryNetWorthPoint(
                new PeriodSummarySnapshotValue(2, date, 90m, NetWorthBasis.AssetsMinusLiabilities, 70m, 40m)),
            null,
            PeriodSummaryUnavailableReason.IncompatibleNetWorthBasis);

        var json = JsonSerializer.Serialize(netWorth, PeriodSummaryContent.JsonOptions);
        var restored = JsonSerializer.Deserialize<PeriodSummaryNetWorth>(json, PeriodSummaryContent.JsonOptions)!;

        Assert.Equal(netWorth, restored);
        Assert.Contains("\"netWorthBasis\":\"AssetsOnly\"", json);
        Assert.Contains("\"netWorthBasis\":\"AssetsMinusLiabilities\"", json);
        Assert.Contains("\"differenceUnavailableReason\":\"IncompatibleNetWorthBasis\"", json);
    }

    /// <summary>
    /// 以固定字面值鎖住已寫入定格報告的 enum 名稱；改名或移除任一成員都會讓舊報告無法讀取。
    /// 名稱刻意寫死，不可改用 <c>Enum.GetNames</c> 產生。
    /// </summary>
    [Theory]
    [InlineData("None", "MissingStartSnapshot")]
    [InlineData("NoHoldings", "MissingEndSnapshot")]
    [InlineData("NoLedgerHistory", "IncompatibleNetWorthBasis")]
    [InlineData("IncompleteLedgerCoverage", "MissingStartSnapshot")]
    [InlineData("PeriodBeforeTrackingStart", "MissingStartSnapshot")]
    [InlineData("InsufficientCashFlows", "MissingStartSnapshot")]
    [InlineData("NoCashFlowSignChange", "MissingStartSnapshot")]
    [InlineData("MissingTerminalValue", "MissingStartSnapshot")]
    [InlineData("MissingOpeningValue", "MissingStartSnapshot")]
    [InlineData("NoConvergence", "MissingStartSnapshot")]
    [InlineData("NonFiniteResult", "MissingStartSnapshot")]
    [InlineData("InsufficientHistoricalPrices", "MissingStartSnapshot")]
    [InlineData("ZeroDenominator", "MissingStartSnapshot")]
    [InlineData("InvalidPeriod", "MissingStartSnapshot")]
    public void PersistedReasonNames_RemainReadable(string stockReason, string summaryReason)
    {
        var json = """
            {
              "schemaVersion": 1,
              "incomeExpense": { "income": 0, "expense": 0, "balance": 0 },
              "topCategories": [],
              "creditCard": { "total": 0, "cards": [] },
              "installments": { "due": 0, "paid": 0, "unpaid": 0, "nextMonthDue": null },
              "netWorth": {
                "start": { "snapshot": null, "unavailableReason": "$summary" },
                "end": { "snapshot": null, "unavailableReason": "$summary" },
                "difference": null,
                "differenceUnavailableReason": "$summary"
              },
              "investment": { "realizedGainLoss": 0, "dividendIncome": 0 },
              "annual": {
                "months": [],
                "twr": { "value": null, "unavailableReason": "$stock" },
                "xirr": { "value": null, "unavailableReason": "$stock" },
                "monthlyReportDifference": null
              }
            }
            """.Replace("$stock", stockReason).Replace("$summary", summaryReason);

        var restored = JsonSerializer.Deserialize<PeriodSummaryContent>(json, PeriodSummaryContent.JsonOptions)!;

        Assert.Equal(stockReason, restored.Annual!.Twr.UnavailableReason.ToString());
        Assert.Equal(stockReason, restored.Annual.Xirr.UnavailableReason.ToString());
        Assert.Equal(summaryReason, restored.NetWorth.Start.UnavailableReason.ToString());
        Assert.Equal(summaryReason, restored.NetWorth.DifferenceUnavailableReason.ToString());
    }

    /// <summary>驗證缺快照的淨值以 null 加原因保存，不以 0 代替。</summary>
    [Fact]
    public void MissingNetWorth_RoundTripsAsNullWithReason()
    {
        var content = new PeriodSummaryContent
        {
            IncomeExpense = new PeriodSummaryIncomeExpense(0m, 0m, 0m),
            TopCategories = [],
            CreditCard = new PeriodSummaryCreditCard(0m, []),
            Installments = new PeriodSummaryInstallments(0m, 0m, 0m, null),
            NetWorth = new PeriodSummaryNetWorth(
                new PeriodSummaryNetWorthPoint(null, PeriodSummaryUnavailableReason.MissingStartSnapshot),
                new PeriodSummaryNetWorthPoint(null, PeriodSummaryUnavailableReason.MissingEndSnapshot),
                null),
            Investment = new PeriodSummaryInvestment(0m, 0m),
        };

        var json = JsonSerializer.Serialize(content, PeriodSummaryContent.JsonOptions);
        var restored = JsonSerializer.Deserialize<PeriodSummaryContent>(json, PeriodSummaryContent.JsonOptions)!;

        Assert.Null(restored.NetWorth.End.Snapshot);
        Assert.Null(restored.NetWorth.Difference);
        Assert.Null(restored.Annual);
        Assert.Equal(PeriodSummaryUnavailableReason.MissingStartSnapshot, restored.NetWorth.Start.UnavailableReason);
        Assert.Equal(PeriodSummaryUnavailableReason.MissingEndSnapshot, restored.NetWorth.End.UnavailableReason);
    }
}
