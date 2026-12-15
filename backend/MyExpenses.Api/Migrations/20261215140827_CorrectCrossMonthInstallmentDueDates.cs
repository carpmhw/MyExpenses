using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyExpenses.Api.Migrations
{
    /// <inheritdoc />
    public partial class CorrectCrossMonthInstallmentDueDates : Migration
    {
        /// <summary>
        /// 一次性校正舊算法把結帳月當成首期繳款月的跨月卡（繳款日小於結帳日）未繳期款。
        /// 只在截止日與「以目前卡片設定、刷卡日與原期序推算的舊日期」完全相符時，原位改成新規則日期；
        /// 已繳、未定日期、未綁卡、已有匯款關聯、同月卡或日期不符者一律保留，不猜測或重複順延。
        /// 舊、新日期都由刷卡月月初加月後才限制月底，與 InstallmentScheduleCalculator 一致。
        /// 由 EF Core 在單一交易內執行，失敗時整批回滾；DatabaseStartupCoordinator 已在遷移前建立 verified backup。
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH candidates AS (
                    SELECT p.Id AS PaymentId,
                           p.DueDate AS DueDate,
                           c.DueDay AS DueDay,
                           date(substr(i.PurchaseDate, 1, 8) || '01',
                                '+' || ((CASE WHEN CAST(substr(i.PurchaseDate, 9, 2) AS INTEGER) > c.StatementDay THEN 1 ELSE 0 END)
                                        + p.Period - 1) || ' months') AS LegacyMonth
                    FROM InstallmentPayments p
                    JOIN Installments i ON i.Id = p.InstallmentId
                    JOIN CreditCards c ON c.Id = i.CardId
                    WHERE p.IsPaid = 0
                      AND p.DueDate IS NOT NULL
                      AND p.Period >= 1
                      AND c.DueDay < c.StatementDay
                      AND NOT EXISTS (SELECT 1 FROM WithdrawalPayments w WHERE w.InstallmentPaymentId = p.Id)
                ),
                months AS (
                    SELECT PaymentId, DueDate, DueDay, LegacyMonth, date(LegacyMonth, '+1 months') AS CorrectedMonth
                    FROM candidates
                ),
                corrections AS (
                    SELECT PaymentId,
                           DueDate,
                           date(LegacyMonth, '+' || (min(DueDay, CAST(strftime('%d', date(LegacyMonth, '+1 months', '-1 days')) AS INTEGER)) - 1) || ' days') AS LegacyDueDate,
                           date(CorrectedMonth, '+' || (min(DueDay, CAST(strftime('%d', date(CorrectedMonth, '+1 months', '-1 days')) AS INTEGER)) - 1) || ' days') AS CorrectedDueDate
                    FROM months
                )
                UPDATE InstallmentPayments
                SET DueDate = corrections.CorrectedDueDate
                FROM corrections
                WHERE InstallmentPayments.Id = corrections.PaymentId
                  AND corrections.DueDate = corrections.LegacyDueDate;
                """);
        }

        /// <summary>
        /// 刻意不做反向調整：無法區分校正結果與升級後新寫入的資料，全表減一月會破壞正確日期。
        /// 需要回退時停寫並依 README 還原升級前的 verified backup 與配套舊版。
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
