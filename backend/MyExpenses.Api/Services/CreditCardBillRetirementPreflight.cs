using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;

namespace MyExpenses.Api.Services;

/// <summary>舊信用卡帳單表退役前的資料保存設定。</summary>
public sealed class CreditCardBillRetirementOptions
{
    public const string SectionName = "LegacyCreditCardBills";

    /// <summary>非空舊帳單的逐欄匯出目錄；應位於版本庫外，預設與 verified backup 同目錄。</summary>
    public string? ExportDirectory { get; set; }

    /// <summary>維運人員核對匯出、備份與外部呼叫端後，確認的匯出內容 SHA-256。</summary>
    public string? ConfirmedExportSha256 { get; set; }
}

/// <summary>
/// 在套用刪除 CreditCardBills 的 migration 前保護舊資料：空表直接放行；非空表必須先逐欄匯出並讀回核對，
/// 再由維運人員以內容雜湊明確確認，否則中止啟動且不套用任何 migration。
/// </summary>
public static class CreditCardBillRetirementPreflight
{
    public const string RetirementMigrationSuffix = "_RetireCreditCardBills";
    private const string TableName = "CreditCardBills";
    private static readonly string[] Columns = ["Id", "CardId", "Period", "TotalAmount", "PaidAmount", "DueDate", "IsPaid"];

    /// <summary>退役 migration 待套用且舊表仍有資料時，產生並驗證匯出，未經相符雜湊確認即拒絕繼續。</summary>
    public static async Task ValidateAsync(
        AppDbContext db,
        CreditCardBillRetirementOptions? options,
        CancellationToken cancellationToken = default)
    {
        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
        if (!pending.Any(migration => migration.EndsWith(RetirementMigrationSuffix, StringComparison.Ordinal)))
            return;

        var rows = await ReadRowsAsync(db, cancellationToken);
        if (rows is null || rows.Count == 0)
            return;

        var exportBytes = JsonSerializer.SerializeToUtf8Bytes(rows, new JsonSerializerOptions { WriteIndented = true });
        var sha256 = Convert.ToHexString(SHA256.HashData(exportBytes)).ToLowerInvariant();
        var exportDirectory = options?.ExportDirectory;
        if (string.IsNullOrWhiteSpace(exportDirectory))
        {
            throw new InvalidOperationException(
                $"{TableName} contains {rows.Count} legacy rows but no export directory is configured; migrations were not applied.");
        }

        var exportPath = Path.Combine(Path.GetFullPath(exportDirectory), $"credit-card-bills-{sha256[..16]}.json");
        await WriteVerifiedExportAsync(exportPath, exportBytes, rows, cancellationToken);

        if (!string.Equals(options!.ConfirmedExportSha256?.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{TableName} contains {rows.Count} legacy rows. A verified field-by-field export was written to {exportPath} " +
                $"(sha256 {sha256}). Keep writes stopped, verify this export and the pre-migration backup, confirm no external " +
                $"caller still uses /api/credit-card-bills, then set {CreditCardBillRetirementOptions.SectionName}__ConfirmedExportSha256={sha256} " +
                "and restart. Migrations were not applied.");
        }
    }

    /// <summary>以原始儲存值讀取全部舊帳單；資料表不存在時回傳 null。</summary>
    private static async Task<List<Dictionary<string, string?>>?> ReadRowsAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
            await connection.OpenAsync(cancellationToken);
        try
        {
            await using var exists = connection.CreateCommand();
            exists.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{TableName}'";
            if (Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken)) == 0)
                return null;

            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {string.Join(", ", Columns)} FROM {TableName} ORDER BY Id";
            var rows = new List<Dictionary<string, string?>>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, string?>(StringComparer.Ordinal);
                for (var index = 0; index < Columns.Length; index++)
                {
                    row[Columns[index]] = reader.IsDBNull(index)
                        ? null
                        : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture);
                }
                rows.Add(row);
            }
            return rows;
        }
        finally
        {
            if (shouldClose)
                await connection.CloseAsync();
        }
    }

    /// <summary>原子寫入匯出檔後讀回逐欄比對；內容不一致時中止，避免以不可信的匯出作為退役依據。</summary>
    private static async Task WriteVerifiedExportAsync(
        string exportPath,
        byte[] exportBytes,
        IReadOnlyList<Dictionary<string, string?>> rows,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(exportPath)!);
        var temporaryPath = exportPath + ".tmp";
        await File.WriteAllBytesAsync(temporaryPath, exportBytes, cancellationToken);
        File.Move(temporaryPath, exportPath, overwrite: true);

        await using var stream = File.OpenRead(exportPath);
        var readBack = await JsonSerializer.DeserializeAsync<List<Dictionary<string, string?>>>(
            stream,
            cancellationToken: cancellationToken);
        var matches = readBack is not null
            && readBack.Count == rows.Count
            && readBack.Zip(rows).All(pair => Columns.All(column =>
                pair.First.TryGetValue(column, out var value) && value == pair.Second[column]));
        if (!matches)
            throw new InvalidOperationException($"Legacy {TableName} export verification failed; migrations were not applied.");
    }
}
