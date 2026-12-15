using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public class InstallmentScheduleCalculatorTests
{
    /// <summary>Verifies purchases before statement day stay in the purchase month.</summary>
    [Fact]
    public void CalculateDueDate_UsesPurchaseMonthWhenPurchaseIsOnOrBeforeStatementDay()
    {
        var dueDate = InstallmentScheduleCalculator.CalculateDueDate(new DateOnly(2026, 6, 10), 15, 23, 1);

        Assert.Equal(new DateOnly(2026, 6, 23), dueDate);
    }

    /// <summary>Verifies purchases after statement day start from the next billing cycle.</summary>
    [Fact]
    public void CalculateDueDate_UsesNextMonthWhenPurchaseIsAfterStatementDay()
    {
        var dueDate = InstallmentScheduleCalculator.CalculateDueDate(new DateOnly(2026, 6, 16), 15, 23, 1);

        Assert.Equal(new DateOnly(2026, 7, 23), dueDate);
    }

    /// <summary>Verifies due dates clamp to the last day of shorter months.</summary>
    [Fact]
    public void CalculateDueDate_ClampsDueDayToMonthEnd()
    {
        var dueDate = InstallmentScheduleCalculator.CalculateDueDate(new DateOnly(2026, 1, 10), 15, 31, 2);

        Assert.Equal(new DateOnly(2026, 2, 28), dueDate);
    }

    /// <summary>驗證繳款日早於結帳日的跨月卡，首期在結帳次月到期，且結帳日當天仍屬當期。</summary>
    [Theory]
    [InlineData(2026, 12, 8, 1, 2027, 1, 9)]
    [InlineData(2026, 12, 23, 1, 2027, 1, 9)]
    [InlineData(2026, 12, 24, 1, 2027, 2, 9)]
    [InlineData(2026, 12, 8, 6, 2027, 6, 9)]
    [InlineData(2026, 11, 30, 2, 2027, 2, 9)]
    public void CalculateDueDate_CrossMonthCardDuesInMonthAfterStatement(
        int year, int month, int day, int period, int dueYear, int dueMonth, int dueDayOfMonth)
    {
        var dueDate = InstallmentScheduleCalculator.CalculateDueDate(new DateOnly(year, month, day), 23, 9, period);

        Assert.Equal(new DateOnly(dueYear, dueMonth, dueDayOfMonth), dueDate);
    }

    /// <summary>驗證繳款日不早於結帳日的同月卡，首期在結帳當月到期。</summary>
    [Fact]
    public void CalculateDueDate_SameMonthCardDuesInStatementMonth()
    {
        var dueDate = InstallmentScheduleCalculator.CalculateDueDate(new DateOnly(2026, 12, 8), 7, 23, 1);

        Assert.Equal(new DateOnly(2027, 1, 23), dueDate);
    }

    /// <summary>驗證月底繳款日逐期以設定日為準，只在短月取月底，不因前期取月底而偏移。</summary>
    [Theory]
    [InlineData(2026, 12, 8, new[] { "2027-01-31", "2027-02-28", "2027-03-31" })]
    [InlineData(2028, 1, 8, new[] { "2028-02-29", "2028-03-31", "2028-04-30" })]
    public void CalculateDueDate_ClampsEachPeriodIndependently(int year, int month, int day, string[] expected)
    {
        var purchaseDate = new DateOnly(year, month, day);

        var dueDates = Enumerable.Range(1, expected.Length)
            .Select(period => InstallmentScheduleCalculator.CalculateDueDate(purchaseDate, 7, 31, period).ToString("yyyy-MM-dd"));

        Assert.Equal(expected, dueDates);
    }

    /// <summary>Verifies installment amounts use the final period to absorb the remainder.</summary>
    [Fact]
    public void CalculateAmounts_AssignsRemainderToFinalPeriod()
    {
        var amounts = InstallmentScheduleCalculator.CalculateAmounts(100m, 3);

        Assert.Equal(new[] { 33m, 33m, 34m }, amounts);
    }

    /// <summary>驗證一期交易的付款金額就是完整總額。</summary>
    [Fact]
    public void CalculateAmounts_AcceptsOnePeriodAsFullAmount()
    {
        var amounts = InstallmentScheduleCalculator.CalculateAmounts(100m, 1);

        Assert.Equal(new[] { 100m }, amounts);
    }

    /// <summary>Verifies schedule amount calculation rejects non-positive totals and periods.</summary>
    [Theory]
    [InlineData(0, 3)]
    [InlineData(-1, 3)]
    [InlineData(100, 0)]
    public void CalculateAmounts_RejectsInvalidInput(decimal totalAmount, int periods)
    {
        Assert.Throws<ArgumentException>(() => InstallmentScheduleCalculator.CalculateAmounts(totalAmount, periods));
    }
}
