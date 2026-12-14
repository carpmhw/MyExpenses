using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class CreditCardBillRetirementTests
{
    private const string BeforeRetirement = "20261214153600_AddCardPaymentTransfers";
    private static readonly string[] Columns = ["Id", "CardId", "Period", "TotalAmount", "PaidAmount", "DueDate", "IsPaid"];

    /// <summary>驗證空的舊帳單表在 verified backup 後直接退役，不需人工確認。</summary>
    [Fact]
    public async Task EmptyLegacyTable_IsRetiredAfterVerifiedBackup()
    {
        await using var workspace = new Workspace();
        await using (var db = await workspace.CreateDatabaseAsync(seedBills: false))
        {
            var coordinator = new DatabaseStartupCoordinator(workspace.BackupService, workspace.Options(null));

            await coordinator.InitializeAsync(db, (_, _) => Task.CompletedTask);

            Assert.True(coordinator.IsReady);
            Assert.False(await TableExistsAsync(db, "CreditCardBills"));
        }
        Assert.Single(Directory.GetFiles(workspace.BackupDirectory, "*.db"));
        Assert.Empty(Directory.GetFiles(workspace.ExportDirectory, "*.json"));
    }

    /// <summary>
    /// 驗證非空舊帳單未經確認時中止啟動：不套用任何 migration、不建立 readiness，但已寫出可逐欄核對的匯出檔。
    /// </summary>
    [Fact]
    public async Task NonEmptyLegacyTable_WithoutConfirmation_BlocksMigrationAndWritesVerifiedExport()
    {
        await using var workspace = new Workspace();
        await using var db = await workspace.CreateDatabaseAsync(seedBills: true);
        var coordinator = new DatabaseStartupCoordinator(workspace.BackupService, workspace.Options(null));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.InitializeAsync(db, (_, _) => Task.CompletedTask));

        Assert.False(coordinator.IsReady);
        Assert.Contains("ConfirmedExportSha256", error.Message);
        Assert.Contains("Migrations were not applied", error.Message);
        Assert.Equal(BeforeRetirement, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(await ReadRowsAsync(db), await ReadExportAsync(workspace.ExportDirectory));
        Assert.False(Directory.Exists(workspace.BackupDirectory) && Directory.GetFiles(workspace.BackupDirectory, "*.db").Length > 0);
    }

    /// <summary>驗證匯出後資料又被改動時，舊的確認雜湊失效並再次阻擋刪表。</summary>
    [Fact]
    public async Task StaleConfirmation_AfterDataChange_StillBlocks()
    {
        await using var workspace = new Workspace();
        await using var db = await workspace.CreateDatabaseAsync(seedBills: true);
        var sha = await CaptureShaAsync(workspace, db);
        await db.Database.ExecuteSqlRawAsync("UPDATE CreditCardBills SET PaidAmount = '1' WHERE Id = 1");
        var coordinator = new DatabaseStartupCoordinator(workspace.BackupService, workspace.Options(sha));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.InitializeAsync(db, (_, _) => Task.CompletedTask));

        Assert.True(await TableExistsAsync(db, "CreditCardBills"));
    }

    /// <summary>
    /// 驗證以相符雜湊確認後才退役，且升級前 verified backup 還原後的舊帳單逐欄、筆數及卡片關係與匯出完全一致。
    /// </summary>
    [Fact]
    public async Task ConfirmedExport_RetiresTableAndBackupRestoresEveryField()
    {
        await using var workspace = new Workspace();
        List<Dictionary<string, string?>> original;
        await using (var db = await workspace.CreateDatabaseAsync(seedBills: true))
        {
            original = await ReadRowsAsync(db);
            var snapshot = new MyExpenses.Api.Models.SnapshotBatch
            {
                Name = "六月月結",
                SnapshotDate = new DateTime(2026, 6, 30, 15, 0, 0, DateTimeKind.Utc),
                TotalAssets = 100000m,
                TotalNetWorth = 100000m,
                IsMonthEnd = true,
                BankDetails = [new MyExpenses.Api.Models.BankDetail { BankName = "甲", AccountNumber = "12345", Balance = 100000m, CurrencyCode = "TWD", BaseCurrencyCode = "TWD" }],
            };
            db.SnapshotBatches.Add(snapshot);
            await db.SaveChangesAsync();
            db.PeriodSummaryReports.Add(new MyExpenses.Api.Models.PeriodSummaryReport
            {
                PeriodType = MyExpenses.Api.Models.PeriodSummaryPeriodType.Month,
                Year = 2026,
                Month = 6,
                GeneratedAtUtc = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                MonthEndSnapshotId = snapshot.Id,
                ContentJson = "{\"frozen\":true,\"withdrawals\":12345.67}",
            });
            await db.SaveChangesAsync();
            var snapshotsBefore = await DumpAsync(db, "SnapshotBatches");
            var reportsBefore = await DumpAsync(db, "PeriodSummaryReports");
            var sha = await CaptureShaAsync(workspace, db);
            var coordinator = new DatabaseStartupCoordinator(workspace.BackupService, workspace.Options(sha));

            await coordinator.InitializeAsync(db, (_, _) => Task.CompletedTask);

            Assert.True(coordinator.IsReady);
            Assert.False(await TableExistsAsync(db, "CreditCardBills"));
            Assert.Equal(snapshotsBefore, await DumpAsync(db, "SnapshotBatches"));
            Assert.Equal(reportsBefore, await DumpAsync(db, "PeriodSummaryReports"));
        }

        var backup = Directory.GetFiles(workspace.BackupDirectory, "*.db").Single();
        var restoredPath = Path.Combine(workspace.Root, "restored.db");
        var restore = await new SqliteRestoreService(new SqliteBackupOptions
        {
            DatabasePath = restoredPath,
            BackupDirectory = workspace.BackupDirectory,
            RetentionLimit = 7,
        }).RestoreVerifiedBackupAsync(backup);
        Assert.True(restore.Succeeded, restore.FailureReason);
        await using var restored = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={restoredPath}").Options);

        var restoredRows = await ReadRowsAsync(restored);
        Assert.Equal(original, restoredRows);
        Assert.Equal(original, await ReadExportAsync(workspace.ExportDirectory));
        Assert.Equal(3, restoredRows.Count);
        await using var orphan = restored.Database.GetDbConnection().CreateCommand();
        await restored.Database.OpenConnectionAsync();
        orphan.CommandText = "SELECT COUNT(*) FROM CreditCardBills b LEFT JOIN CreditCards c ON c.Id = b.CardId WHERE c.Id IS NULL";
        Assert.Equal(0L, await orphan.ExecuteScalarAsync());
        SqliteConnection.ClearAllPools();
    }

    /// <summary>執行一次未確認的啟動以取得匯出雜湊，模擬維運人員核對匯出後取得確認值。</summary>
    private static async Task<string> CaptureShaAsync(Workspace workspace, AppDbContext db)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreditCardBillRetirementPreflight.ValidateAsync(db, workspace.Options(null)));
        const string marker = "ConfirmedExportSha256=";
        var start = error.Message.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return error.Message.Substring(start, 64);
    }

    /// <summary>以原始儲存值讀取舊帳單全部欄位。</summary>
    private static async Task<List<Dictionary<string, string?>>> ReadRowsAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT {string.Join(", ", Columns)} FROM CreditCardBills ORDER BY Id";
        var rows = new List<Dictionary<string, string?>>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(Columns.Select((column, index) => (column, value: reader.IsDBNull(index)
                    ? null
                    : Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture)))
                .ToDictionary(pair => pair.column, pair => pair.value));
        }
        return rows;
    }

    /// <summary>以原始儲存值逐列序列化整張表，用於確認已定格的報告與快照未被改寫。</summary>
    private static async Task<List<string>> DumpAsync(AppDbContext db, string table)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT * FROM {table} ORDER BY Id";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount)
                .Select(index => $"{reader.GetName(index)}={(reader.IsDBNull(index) ? "<null>" : Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture))}")));
        }
        return rows;
    }

    /// <summary>讀取唯一的匯出檔內容。</summary>
    private static async Task<List<Dictionary<string, string?>>> ReadExportAsync(string directory)
    {
        await using var stream = File.OpenRead(Directory.GetFiles(directory, "credit-card-bills-*.json").Single());
        return (await JsonSerializer.DeserializeAsync<List<Dictionary<string, string?>>>(stream))!;
    }

    /// <summary>判斷 SQLite 資料表是否存在。</summary>
    private static async Task<bool> TableExistsAsync(AppDbContext db, string table)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}'";
        return (long)(await command.ExecuteScalarAsync())! == 1;
    }

    /// <summary>提供每個測試獨立的資料庫、備份與匯出目錄。</summary>
    private sealed class Workspace : IAsyncDisposable
    {
        /// <summary>建立暫存工作目錄。</summary>
        public Workspace()
        {
            Root = Directory.CreateTempSubdirectory("myexpenses-bill-retirement-").FullName;
            DatabasePath = Path.Combine(Root, "MyExpenses.db");
            BackupDirectory = Path.Combine(Root, "backups");
            ExportDirectory = Path.Combine(Root, "exports");
            Directory.CreateDirectory(ExportDirectory);
            BackupService = new SqliteBackupService(new SqliteBackupOptions
            {
                DatabasePath = DatabasePath,
                BackupDirectory = BackupDirectory,
                RetentionLimit = 7,
            });
        }

        public string Root { get; }
        public string DatabasePath { get; }
        public string BackupDirectory { get; }
        public string ExportDirectory { get; }
        public SqliteBackupService BackupService { get; }

        /// <summary>建立指定確認雜湊的退役設定。</summary>
        public CreditCardBillRetirementOptions Options(string? sha)
            => new() { ExportDirectory = ExportDirectory, ConfirmedExportSha256 = sha };

        /// <summary>建立停在退役前 migration 的實體資料庫，可選擇寫入三筆舊帳單。</summary>
        public async Task<AppDbContext> CreateDatabaseAsync(bool seedBills)
        {
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={DatabasePath}").Options);
            await db.Database.MigrateAsync(BeforeRetirement);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
                VALUES ('甲卡', '1234', 1, 15, '50000', '2026-01-01', '2026-01-01'),
                       ('乙卡', '5678', 5, 20, '80000', '2026-01-01', '2026-01-01');
                """);
            if (seedBills)
            {
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO CreditCardBills (CardId, Period, TotalAmount, PaidAmount, DueDate, IsPaid) VALUES
                        (1, '2026-05', '12345.67', '0', '2026-06-15', 0),
                        (1, ' 2026-06 ', '8000', '8000', '2026-07-15', 1),
                        (2, '2026-06', '0.5', '0.25', '2026-07-20', 0);
                    """);
            }
            return db;
        }

        /// <summary>清除暫存資料。</summary>
        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
