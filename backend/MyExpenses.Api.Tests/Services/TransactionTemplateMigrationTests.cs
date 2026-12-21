using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class TransactionTemplateMigrationTests
{
    private const string BeforeTemplates = "20261220152709_AddInstallmentCategory";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReferenceTables_UseAutoincrementOnFreshAndUpgradedDatabases(bool upgrade)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        if (upgrade) await db.Database.MigrateAsync(BeforeTemplates);
        await db.Database.MigrateAsync();

        var tables = await DumpAsync(connection, """
            SELECT name FROM sqlite_schema
            WHERE type = 'table' AND name IN ('Categories', 'PaymentMethods', 'CreditCards')
              AND sql LIKE '%AUTOINCREMENT%'
            ORDER BY name
            """);
        Assert.Equal(new[] { "Categories", "CreditCards", "PaymentMethods" }, tables);
    }

    /// <summary>驗證升級只新增空的範本表，既有交易、刷卡與參照資料逐欄不變。</summary>
    [Fact]
    public async Task Migration_AddsEmptyTemplateTableAndKeepsExistingData()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync(BeforeTemplates);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Categories (Name, Type, Icon, Color, SortOrder, SystemCode) VALUES ('飲食', 1, '', '', 1, 'meal');
            INSERT INTO PaymentMethods (Name, Icon, SortOrder, Color, SystemCode) VALUES ('現金', '', 1, '#000', 'cash');
            INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
            VALUES ('卡片', '1234', 15, 3, '0', '2026-08-01', '2026-08-01');
            INSERT INTO Transactions (Type, Amount, Date, Description, CategoryId, PaymentMethodId, CreatedAt)
            VALUES (1, '150.25', '2026-08-01', '午餐', 1, 1, '2026-08-01');
            INSERT INTO Installments (CardId, CategoryId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt, Description)
            VALUES (1, 1, '300', 1, '300', '2026-08-01', '2026-08-01', '刷卡');
            """);
        string[] tables = ["Transactions", "Installments", "Categories", "PaymentMethods", "CreditCards"];
        var before = new List<string>();
        foreach (var table in tables) before.AddRange(await DumpAsync(connection, $"SELECT * FROM {table} ORDER BY Id"));

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Empty(await db.TransactionTemplates.ToListAsync());
        var after = new List<string>();
        foreach (var table in tables) after.AddRange(await DumpAsync(connection, $"SELECT * FROM {table} ORDER BY Id"));
        Assert.Equal(before, after);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_list('TransactionTemplates')";
        Assert.Null(await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", await command.ExecuteScalarAsync());
    }

    /// <summary>
    /// 範本保存裸 ID 的前提：類別、支付方式與信用卡表皆為 AUTOINCREMENT，
    /// 刪除最大 ID 後新增的資料不會沿用舊 ID，失效參照不會被重新指向其他項目。
    /// </summary>
    [Theory]
    [InlineData("Categories", "INSERT INTO Categories (Name, Type, Icon, Color, SortOrder) VALUES ('x', 1, '', '', 1)")]
    [InlineData("PaymentMethods", "INSERT INTO PaymentMethods (Name, Icon, SortOrder, Color) VALUES ('x', '', 1, '#000')")]
    [InlineData("CreditCards", "INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt) VALUES ('x', '1234', 1, 2, '0', '2026-08-01', '2026-08-01')")]
    public async Task ReferenceTables_DoNotReuseDeletedIds(string table, string insert)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync(insert);
        var deleted = (await DumpAsync(connection, $"SELECT MAX(Id) FROM {table}")).Single();
        await db.Database.ExecuteSqlRawAsync($"DELETE FROM {table} WHERE Id = {deleted}");

        await db.Database.ExecuteSqlRawAsync(insert);

        var reused = (await DumpAsync(connection, $"SELECT MAX(Id) FROM {table}")).Single();
        Assert.True(int.Parse(reused) > int.Parse(deleted), $"{table} 重用了已刪除的 ID {deleted}");
    }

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
}
