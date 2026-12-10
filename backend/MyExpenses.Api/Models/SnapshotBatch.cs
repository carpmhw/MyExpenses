using System.ComponentModel.DataAnnotations.Schema;

namespace MyExpenses.Api.Models;

public class SnapshotBatch
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime SnapshotDate { get; set; }
    public string? Notes { get; set; }
    public decimal TotalAssets { get; set; }
    public decimal? TotalLiabilities { get; set; }
    public decimal TotalNetWorth { get; set; }
    public NetWorthBasis NetWorthBasis { get; set; } = NetWorthBasis.AssetsOnly;
    public DateTime? ExchangeRateUpdatedAt { get; set; }
    public bool ExchangeRateIsStale { get; set; }
    public decimal TotalBankBalance { get; set; }
    public decimal TotalStockValue { get; set; }
    public decimal TotalStockCost { get; set; }
    public List<BankDetail> BankDetails { get; set; } = [];
    public List<StockDetail> StockDetails { get; set; } = [];

    /// <summary>
    /// 是否被總結報告引用為月結快照；查詢時由報告反向推得，不落地保存。
    /// 僅快照列表與單筆查詢會填值，其他回應恆為 false。
    /// </summary>
    [NotMapped]
    public bool IsMonthEnd { get; set; }
}

public class BankDetail
{
    public string BankName { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "TWD";
    public decimal Balance { get; set; }
    public decimal ExchangeRate { get; set; } = 1m;
    public string BaseCurrencyCode { get; set; } = "TWD";
    public decimal ConvertedBalance { get; set; }
}

public class StockDetail
{
    public string Name { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public StockInstrumentType InstrumentType { get; set; } = StockInstrumentType.Stock;
    public decimal Shares { get; set; }
    public decimal BuyPrice { get; set; }
    public decimal CurrentPrice { get; set; }
    public decimal MarketValue { get; set; }
    public decimal GainLoss { get; set; }
}
