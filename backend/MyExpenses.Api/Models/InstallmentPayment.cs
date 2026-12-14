using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace MyExpenses.Api.Models;

public class InstallmentPayment
{
    public int Id { get; set; }
    public int InstallmentId { get; set; }
    public int Period { get; set; }
    public decimal Amount { get; set; }
    /// <summary>實際繳款日（不包含時間）</summary>
    public DateOnly? PaidDate { get; set; }
    public bool IsPaid { get; set; }
    /// <summary>繳款截止日（不包含時間）</summary>
    public DateOnly? DueDate { get; set; }

    public Installment Installment { get; set; } = null!;
    /// <summary>結清此期款的網路匯款關聯；序列化時只公開 LinkedWithdrawalId 以避免循環。</summary>
    [JsonIgnore]
    public WithdrawalPayment? WithdrawalLink { get; set; }

    /// <summary>已載入關聯時回傳結清此期的匯款識別；查詢未 Include 關聯時為 null。</summary>
    [NotMapped]
    public int? LinkedWithdrawalId => WithdrawalLink?.WithdrawalId;
}
