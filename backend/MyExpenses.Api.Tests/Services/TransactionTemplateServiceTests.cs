using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class TransactionTemplateServiceTests : IAsyncLifetime
{
    // 種子資料的固定 ID：收入類別 1、支出類別 2、現金 1、信用卡支付方式 2、卡片 1。
    private const int IncomeCategory = 1;
    private const int ExpenseCategory = 2;
    private const int Cash = 1;
    private const int CreditCardMethod = 2;
    private const int Card = 1;

    private readonly SqliteConnection _connection = new("Data Source=:memory:;Foreign Keys=True");
    private AppDbContext _db = null!;
    private TransactionTemplateService _service = null!;

    /// <summary>建立已套用全部 migration 的隔離資料庫與三種參照資料。</summary>
    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.MigrateAsync();
        await _db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Categories (Name, Type, Icon, Color, SortOrder, SystemCode) VALUES ('薪資', 0, '', '', 1, 'salary');
            INSERT INTO Categories (Name, Type, Icon, Color, SortOrder, SystemCode) VALUES ('飲食', 1, '', '', 2, 'meal');
            INSERT INTO PaymentMethods (Name, Icon, SortOrder, Color, SystemCode) VALUES ('現金', '', 1, '#000', 'cash');
            INSERT INTO PaymentMethods (Name, Icon, SortOrder, Color, SystemCode) VALUES ('信用卡', '', 2, '#000', 'credit-card');
            INSERT INTO CreditCards (BankName, LastFourDigits, StatementDay, DueDay, CreditLimit, CreatedAt, UpdatedAt)
            VALUES ('卡片', '1234', 15, 3, '0', '2026-08-01', '2026-08-01');
            """);
        _service = new TransactionTemplateService(_db, TimeProvider.System);
    }

    /// <summary>釋放資料庫 context 與記憶體連線。</summary>
    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static TransactionTemplateRequest Expense(string? name = "午餐") => new(name, TransactionTemplateKind.Expense, 150m, ExpenseCategory, Cash, null, "午餐", "公司附近", null);
    private static TransactionTemplateRequest Income() => new("薪水", TransactionTemplateKind.Income, 50000m, IncomeCategory, Cash, null, "月薪", null, null);
    private static TransactionTemplateRequest Credit(int? periods = 12) => new("手機", TransactionTemplateKind.CreditCard, 24000m, ExpenseCategory, null, Card, "手機分期", null, periods);

    /// <summary>三種範本皆可保存；名稱與文字去除前後空白，空白文字存為 null，金額沿用原精度。</summary>
    [Fact]
    public async Task Create_SavesAllThreeKindsWithTrimmedTextAndOriginalPrecision()
    {
        var expense = await _service.CreateAsync(Expense("  午餐  ") with { Amount = 150.75m, Notes = "   " });
        var income = await _service.CreateAsync(Income());
        var credit = await _service.CreateAsync(Credit());

        Assert.Equal(("午餐", 150.75m, (string?)null), (expense.Name, expense.Amount, expense.Notes));
        Assert.Equal(TransactionTemplateKind.Income, income.Kind);
        Assert.Equal((Card, 12, (int?)null), (credit.CardId, credit.Periods, credit.PaymentMethodId));
        Assert.Equal(new TransactionTemplateReferences(TemplateReferenceState.Valid, TemplateReferenceState.Unset, TemplateReferenceState.Valid), credit.References);
        var stored = await _db.TransactionTemplates.AsNoTracking().SingleAsync(item => item.Id == expense.Id);
        Assert.Equal(150.75m, stored.Amount);
        Assert.Equal(0, await _db.Transactions.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>金額、類別、支付方式與卡片都可留空，代表套用時由使用者或預設值補上。</summary>
    [Fact]
    public async Task Create_AllowsOptionalAmountAndReferences()
    {
        var expense = await _service.CreateAsync(new("只有名稱", TransactionTemplateKind.Expense, null, null, null, null, null, null, null));
        var credit = await _service.CreateAsync(new("任一卡", TransactionTemplateKind.CreditCard, null, null, null, null, null, null, 1));

        Assert.Null(expense.Amount);
        Assert.Equal(new TransactionTemplateReferences(TemplateReferenceState.Unset, TemplateReferenceState.Unset, TemplateReferenceState.Unset), expense.References);
        Assert.Equal((int?)null, credit.CardId);
    }

    public static TheoryData<string, TransactionTemplateRequest> InvalidRequests => new()
    {
        { "name", Expense("   ") },
        { "name", Expense(null) },
        { "name", Expense(new string('名', 101)) },
        { "kind", Expense() with { Kind = null } },
        { "amount", Expense() with { Amount = 0m } },
        { "amount", Expense() with { Amount = -1m } },
        { "description", Expense() with { Description = new string('描', 501) } },
        { "notes", Expense() with { Notes = new string('備', 1001) } },
        // 一般收支不可帶刷卡欄位，類別必須同型別，支付方式不可是信用卡。
        { "cardId", Expense() with { CardId = Card } },
        { "periods", Income() with { Periods = 1 } },
        { "categoryId", Income() with { CategoryId = ExpenseCategory } },
        { "categoryId", Expense() with { CategoryId = 999 } },
        { "paymentMethodId", Expense() with { PaymentMethodId = CreditCardMethod } },
        { "paymentMethodId", Expense() with { PaymentMethodId = 999 } },
        // 刷卡不可帶一般收支欄位，只能用支出類別，期數必填且限 1–60。
        { "paymentMethodId", Credit() with { PaymentMethodId = Cash } },
        { "notes", Credit() with { Notes = "備註" } },
        { "categoryId", Credit() with { CategoryId = IncomeCategory } },
        { "cardId", Credit() with { CardId = 999 } },
        { "periods", Credit(null) },
        { "periods", Credit(0) },
        { "periods", Credit(61) },
        { "categoryId", Credit() with { CategoryId = 0 } },
    };

    /// <summary>非法內容以對應欄位錯誤拒絕，且不寫入任何範本。</summary>
    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Create_RejectsInvalidContentWithFieldError(string field, TransactionTemplateRequest request)
    {
        var exception = await Assert.ThrowsAsync<TransactionTemplateValidationException>(() => _service.CreateAsync(request));

        Assert.Contains(field, exception.Errors.Keys);
        Assert.Empty(await _db.TransactionTemplates.ToListAsync());
    }

    /// <summary>刷卡期數上下限 1 與 60 都可保存。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(60)]
    public async Task Create_AcceptsPeriodBoundaries(int periods)
    {
        var saved = await _service.CreateAsync(Credit(periods));

        Assert.Equal(periods, saved.Periods);
    }
}
