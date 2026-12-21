using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class InstallmentCategoryMigrationTests
{
    private const string BeforeInstallmentCategory = "20261215140827_CorrectCrossMonthInstallmentDueDates";

    /// <summary>驗證升級後既有刷卡全部未分類，且分期、期款、匯款關聯與舊普通交易逐欄保留。</summary>
    [Fact]
    public async Task Migration_LeavesLegacyPurchasesUncategorizedAndKeepsPayments()
    {
        await using var connection = await OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.MigrateAsync(BeforeInstallmentCategory);
        await SeedLegacyAsync(db);
        var installmentsBefore = await DumpAsync(connection, "SELECT Id, TransactionId, CardId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt, Description FROM Installments ORDER BY Id");
        var paymentsBefore = await DumpAsync(connection, "SELECT * FROM InstallmentPayments ORDER BY Id");
        var linksBefore = await DumpAsync(connection, "SELECT * FROM WithdrawalPayments ORDER BY Id");
        var transactionsBefore = await DumpAsync(connection, "SELECT * FROM Transactions ORDER BY Id");

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.All(await db.Installments.AsNoTracking().ToListAsync(), item => Assert.Null(item.CategoryId));
        Assert.Equal(installmentsBefore, await DumpAsync(connection, "SELECT Id, TransactionId, CardId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt, Description FROM Installments ORDER BY Id"));
        Assert.Equal(paymentsBefore, await DumpAsync(connection, "SELECT * FROM InstallmentPayments ORDER BY Id"));
        Assert.Equal(linksBefore, await DumpAsync(connection, "SELECT * FROM WithdrawalPayments ORDER BY Id"));
        Assert.Equal(transactionsBefore, await DumpAsync(connection, "SELECT * FROM Transactions ORDER BY Id"));
        Assert.Contains("IX_Installments_CategoryId", await DumpAsync(connection, "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Installments'"));
        await AssertIntegrityAsync(connection);
    }

    /// <summary>驗證使用中的類別不可直接刪除，刷卡分類也不能指向不存在的類別。</summary>
    [Theory]
    [InlineData("DELETE FROM Categories WHERE Id = 1")]
    [InlineData("UPDATE Installments SET CategoryId = 999 WHERE Id = 1")]
    public async Task CategoryForeignKey_RejectsDeletingUsedCategoryAndUnknownCategory(string sql)
    {
        await using var connection = await OpenAsync();
        await using var db = CreateContext(connection);
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Categories (Name, Type, Icon, Color, SortOrder, SystemCode) VALUES ('飲食', 1, '', '', 1, 'meal');
            INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
            VALUES ('卡片', '1234', 15, 3, '0', '2026-08-01', '2026-08-01');
            INSERT INTO Installments (CardId, CategoryId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt)
            VALUES (1, 1, '500', 1, '500', '2026-09-05', '2026-09-05');
            """);

        var exception = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));

        Assert.Contains("FOREIGN KEY", exception.Message);
        Assert.Equal(1, await db.Categories.CountAsync());
        Assert.Equal(1, (await db.Installments.AsNoTracking().SingleAsync()).CategoryId);
    }

    /// <summary>寫入升級前的分期、已繳與未繳期款、匯款關聯及舊複合普通交易。</summary>
    private static async Task SeedLegacyAsync(AppDbContext db)
        => await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Categories (Name, Type, Icon, Color, SortOrder, SystemCode) VALUES ('飲食', 1, '', '', 1, 'meal');
            INSERT INTO PaymentMethods (Name, Icon, SortOrder, Color, SystemCode) VALUES ('信用卡', '', 1, '#000', 'credit-card');
            INSERT INTO BankAccounts (BankName, AccountNumber, Balance, AccountType, CurrencyCode, CreatedAt, UpdatedAt)
            VALUES ('銀行', '12345', '0', '活期', 'TWD', '2026-08-01', '2026-08-01');
            INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
            VALUES ('卡片', '1234', 15, 3, '0', '2026-08-01', '2026-08-01');
            INSERT INTO Transactions (Type, Amount, Date, Description, CategoryId, PaymentMethodId, CreatedAt)
            VALUES (1, '1200', '2026-07-01', '舊複合', 1, 1, '2026-07-01');
            INSERT INTO Installments (TransactionId, CardId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt, Description)
            VALUES (1, 1, '1200', 2, '600', '2026-07-01', '2026-07-01', '舊複合');
            INSERT INTO Installments (CardId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt, Description)
            VALUES (1, '300.5', 1, '300.5', '2026-08-01', '2026-08-01', '單獨刷卡');
            INSERT INTO InstallmentPayments (InstallmentId, Period, Amount, IsPaid, DueDate, PaidDate)
            VALUES (1, 1, '600', 1, '2026-08-03', '2026-08-02');
            INSERT INTO InstallmentPayments (InstallmentId, Period, Amount, IsPaid, DueDate, PaidDate)
            VALUES (1, 2, '600', 0, '2026-09-03', NULL);
            INSERT INTO InstallmentPayments (InstallmentId, Period, Amount, IsPaid, DueDate, PaidDate)
            VALUES (2, 1, '300.5', 0, '2026-09-03', NULL);
            INSERT INTO Withdrawals (Amount, Date, BankAccountId, Kind, BalanceApplied, AppliedCurrencyCode, CardId, DueMonth, SelectedTotal, Difference)
            VALUES ('600', '2026-08-02', 1, 'CardTransfer', 1, 'TWD', 1, '2026-08', '600', '0');
            INSERT INTO WithdrawalPayments (WithdrawalId, InstallmentPaymentId, Amount) VALUES (1, 1, '600');
            """);

    /// <summary>以 SQLite 原始值輸出查詢結果，供升級前後逐欄比對。</summary>
    private static async Task<List<string>> DumpAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "<null>" : Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture))));
        return rows;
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
