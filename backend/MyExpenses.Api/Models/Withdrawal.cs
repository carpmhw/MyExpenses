namespace MyExpenses.Api.Models;

/// <summary>提款與轉帳類型：ATM 現金提領或信用卡網路匯款。</summary>
public enum WithdrawalKind
{
    Atm,
    CardTransfer,
}

public class Withdrawal
{
    public int Id { get; set; }
    /// <summary>實際自銀行帳戶流出的原幣金額。</summary>
    public decimal Amount { get; set; }
    /// <summary>提領日期（不包含時間）</summary>
    public DateOnly Date { get; set; }
    public string? Description { get; set; }
    public int BankAccountId { get; set; }
    public WithdrawalKind Kind { get; set; } = WithdrawalKind.Atm;
    /// <summary>是否已將 Amount 自帳戶餘額扣除；升級前既有紀錄一律為 false，只能由命令服務設定。</summary>
    public bool BalanceApplied { get; set; }
    /// <summary>扣帳當下的帳戶幣別，用於更正或撤銷時拒絕跨幣加減。</summary>
    public string? AppliedCurrencyCode { get; set; }
    /// <summary>網路匯款繳納的信用卡；ATM 一律為 null。</summary>
    public int? CardId { get; set; }
    /// <summary>網路匯款繳納的截止年月（yyyy-MM）。</summary>
    public string? DueMonth { get; set; }
    /// <summary>以伺服器重讀期款金額計算的勾選合計；ATM 與未關聯期款的匯款為 null。</summary>
    public decimal? SelectedTotal { get; set; }
    /// <summary>有號差額：實付減勾選合計，負數為少繳（如回饋折抵），正數為多繳；無勾選合計時為 null。</summary>
    public decimal? Difference { get; set; }

    public BankAccount BankAccount { get; set; } = null!;
    public CreditCard? Card { get; set; }
    public ICollection<WithdrawalPayment> Payments { get; set; } = new List<WithdrawalPayment>();
}

/// <summary>網路匯款與其結清期款的關聯；每一期款最多只能被一筆匯款結清。</summary>
public class WithdrawalPayment
{
    public int Id { get; set; }
    public int WithdrawalId { get; set; }
    public int InstallmentPaymentId { get; set; }
    /// <summary>結清當下的期款金額，供核對與撤銷預覽。</summary>
    public decimal Amount { get; set; }

    public Withdrawal Withdrawal { get; set; } = null!;
    public InstallmentPayment InstallmentPayment { get; set; } = null!;
}
