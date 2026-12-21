using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class RecurringTransactionMigrationTests
{
    private const string BeforeRecurring = "20261220164331_AddTransactionTemplates";

    /// <summary>空庫套用全部 migration 後只有空的規則表，不會預建規則、期別或任何交易。</summary>
    [Fact]
    public async Task EmptyDatabase_CreatesEmptyTablesWithoutSeedingRulesOrTransactions()
    {
        await using var connection = await OpenAsync();
        await using var db = CreateDb(connection);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.RecurringRules.ToListAsync());
        Assert.Empty(await db.RecurringRuleVersions.ToListAsync());
        Assert.Empty(await db.RecurringRulePauses.ToListAsync());
        Assert.Empty(await db.RecurringOccurrences.ToListAsync());
        Assert.Equal(0, await db.Transactions.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await db.Installments.CountAsync());
    }

    /// <summary>舊庫升級逐欄保留既有資料，不從過去消費推測規則，也不新增交易或期款。</summary>
    [Fact]
    public async Task Upgrade_KeepsExistingDataAndInfersNoRules()
    {
        await using var connection = await OpenAsync();
        await using var db = CreateDb(connection);
        await db.Database.MigrateAsync(BeforeRecurring);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Categories (Name, Type, Icon, Color, SortOrder, SystemCode) VALUES ('訂閱', 1, '', '', 1, 'sub');
            INSERT INTO PaymentMethods (Name, Icon, SortOrder, Color, SystemCode) VALUES ('現金', '', 1, '#000', 'cash');
            INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
            VALUES ('卡片', '1234', 15, 3, '0', '2026-08-01', '2026-08-01');
            INSERT INTO Transactions (Type, Amount, Date, Description, CategoryId, PaymentMethodId, CreatedAt)
            VALUES (1, '390', '2026-07-05', '影音訂閱', 1, 1, '2026-07-05'), (1, '390', '2026-08-05', '影音訂閱', 1, 1, '2026-08-05');
            INSERT INTO Installments (CardId, CategoryId, TotalAmount, Periods, PerPeriod, PurchaseDate, CreatedAt, Description)
            VALUES (1, 1, '149', 1, '149', '2026-08-01', '2026-08-01', '音樂訂閱');
            """);
        string[] tables = ["Transactions", "Installments", "InstallmentPayments", "TransactionTemplates", "IdempotencyRecords"];
        var before = await DumpAsync(connection, tables);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(before, await DumpAsync(connection, tables));
        Assert.Empty(await db.RecurringRules.ToListAsync());
        Assert.Empty(await db.RecurringOccurrences.ToListAsync());
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", await command.ExecuteScalarAsync());
    }

    /// <summary>同一規則同一原到期日只能有一筆處理紀錄；不同規則同日互不影響。</summary>
    [Fact]
    public async Task Occurrences_AreUniquePerRuleAndDueDate()
    {
        await using var connection = await OpenAsync();
        await using var db = CreateDb(connection);
        await db.Database.MigrateAsync();
        RecurringRule Rule() => new()
        {
            Kind = RecurringRuleKind.Expense, StartDate = new DateOnly(2026, 1, 1), IntervalUnit = RecurringIntervalUnit.Month, IntervalCount = 1,
            Versions = [new RecurringRuleVersion { EffectiveFrom = new DateOnly(2026, 1, 1), Amount = 100m, Description = "x" }],
        };
        var first = Rule();
        var second = Rule();
        db.RecurringRules.AddRange(first, second);
        await db.SaveChangesAsync();
        RecurringOccurrence Occurrence(int ruleId, RecurringOccurrenceStatus status) => new()
        {
            RuleId = ruleId, DueDate = new DateOnly(2026, 1, 1), Status = status, ProcessedAtUtc = DateTime.UtcNow,
        };
        db.RecurringOccurrences.AddRange(Occurrence(first.Id, RecurringOccurrenceStatus.Skipped), Occurrence(second.Id, RecurringOccurrenceStatus.Skipped));
        await db.SaveChangesAsync();

        db.RecurringOccurrences.Add(Occurrence(first.Id, RecurringOccurrenceStatus.Confirmed));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>以實際 SQLite 值輸出各表，供升級前後逐欄比對。</summary>
    private static async Task<List<string>> DumpAsync(SqliteConnection connection, string[] tables)
    {
        var rows = new List<string>();
        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY Id";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(table + ":" + string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "<null>" : Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture))));
        }
        return rows;
    }

    /// <summary>開啟啟用外鍵的隔離記憶體資料庫。</summary>
    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        return connection;
    }

    private static AppDbContext CreateDb(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
}
