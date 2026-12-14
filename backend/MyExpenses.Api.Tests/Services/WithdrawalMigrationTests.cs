using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class WithdrawalMigrationTests
{
    private const string BeforeWithdrawalSync = "20261210152411_AddPeriodSummaryReports";

    /// <summary>驗證升級後既有提款全為未同步 ATM 且餘額不變；升級後補登較早日期的提款仍會同步扣款。</summary>
    [Fact]
    public async Task Migration_MarksLegacyRowsUnsyncedAndBackfilledCreateStillDeducts()
    {
        await using var connection = await OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.MigrateAsync(BeforeWithdrawalSync);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO BankAccounts (BankName, AccountNumber, Balance, AccountType, CurrencyCode, CreatedAt, UpdatedAt)
            VALUES ('既有銀行', '12345', '10000', '活期', 'TWD', '2026-08-01', '2026-08-01');
            INSERT INTO Withdrawals (Amount, Date, BankAccountId, Description) VALUES ('3000', '2026-08-02', 1, '舊提款一');
            INSERT INTO Withdrawals (Amount, Date, BankAccountId, Description) VALUES ('1500.5', '2026-09-02', 1, '舊提款二');
            """);

        await db.Database.MigrateAsync();

        var legacy = await db.Withdrawals.AsNoTracking().OrderBy(item => item.Id).ToListAsync();
        Assert.All(legacy, item =>
        {
            Assert.Equal(WithdrawalKind.Atm, item.Kind);
            Assert.False(item.BalanceApplied);
            Assert.Null(item.AppliedCurrencyCode);
            Assert.Null(item.CardId);
        });
        Assert.Equal(new[] { 3000m, 1500.5m }, legacy.Select(item => item.Amount));
        Assert.Equal(10000m, (await db.BankAccounts.SingleAsync()).Balance);

        var service = new WithdrawalCommandService(db);
        var created = await service.CreateAsync(new CreateWithdrawalRequest
        {
            Kind = WithdrawalKind.Atm,
            Amount = 800m,
            Date = new DateOnly(2026, 1, 3),
            BankAccountId = 1,
        }, Guid.NewGuid().ToString());
        await service.DeleteAsync(legacy[0].Id);

        Assert.True(created.Withdrawal.BalanceApplied);
        db.ChangeTracker.Clear();
        Assert.Equal(9200m, (await db.BankAccounts.SingleAsync()).Balance);
        await AssertIntegrityAsync(connection);
    }

    /// <summary>驗證資料庫拒絕同一期款重複關聯，且刪除期款、分期或匯款都不會級聯破壞關聯。</summary>
    [Theory]
    [InlineData("INSERT INTO WithdrawalPayments (WithdrawalId, InstallmentPaymentId, Amount) VALUES (2, 1, '100')", "UNIQUE")]
    [InlineData("DELETE FROM InstallmentPayments WHERE Id = 1", "FOREIGN KEY")]
    [InlineData("DELETE FROM Installments WHERE Id = 1", "FOREIGN KEY")]
    [InlineData("DELETE FROM Withdrawals WHERE Id = 1", "FOREIGN KEY")]
    [InlineData("DELETE FROM CreditCards WHERE Id = 1", "FOREIGN KEY")]
    public async Task WithdrawalPayments_RejectDuplicateAndDestructiveCascade(string sql, string expectedError)
    {
        await using var connection = await OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO BankAccounts (BankName, AccountNumber, Balance, AccountType, CurrencyCode, CreatedAt, UpdatedAt)
            VALUES ('銀行', '12345', '0', '活期', 'TWD', '2026-08-01', '2026-08-01');
            INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
            VALUES ('卡片', '1234', 1, 15, '0', '2026-08-01', '2026-08-01');
            INSERT INTO Installments (CardId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt)
            VALUES (1, '100', 1, '100', '2026-07-01', '2026-07-01');
            INSERT INTO InstallmentPayments (InstallmentId, Period, Amount, IsPaid, DueDate, PaidDate)
            VALUES (1, 1, '100', 1, '2026-07-15', '2026-07-10');
            INSERT INTO Withdrawals (Amount, Date, BankAccountId, Kind, BalanceApplied, AppliedCurrencyCode, CardId, DueMonth, SelectedTotal, Difference)
            VALUES ('100', '2026-07-10', 1, 'CardTransfer', 1, 'TWD', 1, '2026-07', '100', '0');
            INSERT INTO Withdrawals (Amount, Date, BankAccountId, Kind, BalanceApplied, AppliedCurrencyCode, CardId, DueMonth, SelectedTotal, Difference)
            VALUES ('100', '2026-07-11', 1, 'CardTransfer', 1, 'TWD', 1, '2026-07', '100', '0');
            INSERT INTO WithdrawalPayments (WithdrawalId, InstallmentPaymentId, Amount) VALUES (1, 1, '100');
            """);

        var exception = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));

        Assert.Contains(expectedError, exception.Message);
        Assert.Equal(1, await db.WithdrawalPayments.CountAsync());
        Assert.Equal(1, await db.InstallmentPayments.CountAsync());
        Assert.Equal(2, await db.Withdrawals.CountAsync());
    }

    /// <summary>開啟啟用外鍵檢查的隔離記憶體資料庫。</summary>
    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>建立共用指定連線的資料庫 context。</summary>
    private static AppDbContext CreateContext(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    /// <summary>確認資料庫完整性與外鍵一致性。</summary>
    private static async Task AssertIntegrityAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA foreign_key_check";
        Assert.Null(await command.ExecuteScalarAsync());
    }
}
