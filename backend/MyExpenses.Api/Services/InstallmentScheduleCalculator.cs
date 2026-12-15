namespace MyExpenses.Api.Services;

public static class InstallmentScheduleCalculator
{
    /// <summary>Splits a positive total into periods and assigns any remainder to the final period.</summary>
    public static IReadOnlyList<decimal> CalculateAmounts(decimal totalAmount, int periods)
    {
        if (totalAmount <= 0)
            throw new ArgumentException("總金額必須大於零", nameof(totalAmount));
        if (periods < 1)
            throw new ArgumentException("期數必須至少為 1 期", nameof(periods));

        var perPeriod = Math.Floor(totalAmount / periods);
        var remainder = totalAmount - perPeriod * periods;
        var amounts = Enumerable.Repeat(perPeriod, periods).ToArray();
        amounts[^1] += remainder;
        return amounts;
    }

    /// <summary>
    /// 依刷卡日與卡片週期計算指定期序的預計繳款截止日。
    /// 先決定結帳月（刷卡日晚於結帳日才進入次月），再決定繳款月（繳款日早於結帳日才順延一月），
    /// 最後才按期序加月並把日數限制在該月天數內，避免從短月月底逐月累加造成偏移。
    /// 前端 calculatePreviewDueDate 必須維持相同規則。
    /// </summary>
    public static DateOnly CalculateDueDate(DateOnly purchaseDate, int statementDay, int dueDay, int periodIndex)
    {
        var statementOffset = purchaseDate.Day > statementDay ? 1 : 0;
        var dueOffset = dueDay < statementDay ? 1 : 0;
        var monthIndex = purchaseDate.Year * 12 + purchaseDate.Month - 1 + statementOffset + dueOffset + periodIndex - 1;

        var year = monthIndex / 12;
        var month = monthIndex % 12 + 1;
        var day = Math.Min(dueDay, DateTime.DaysInMonth(year, month));

        return new DateOnly(year, month, day);
    }
}
