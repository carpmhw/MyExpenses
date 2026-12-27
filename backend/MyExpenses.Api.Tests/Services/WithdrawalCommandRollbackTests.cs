using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class WithdrawalCommandRollbackTests
{
    /// <summary>驗證回執保存失敗時提款、扣款與回執全部回復，之後以同鍵重試只建立一次。</summary>
    [Fact]
    public async Task CreateAtm_ReceiptFailure_RollsBackAndAllowsRetry()
    {
        await using var fixture = await Fixture.CreateAsync();
        var key = Guid.NewGuid().ToString();
        var request = new CreateWithdrawalRequest
        {
            Kind = WithdrawalKind.Atm,
            Amount = 1000m,
            Date = new DateOnly(2026, 7, 1),
            BankAccountId = fixture.AccountId,
        };
        fixture.Db.FailOnSaveNumber(2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CreateAsync(request, key));

        fixture.Db.DisableFailure();
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(10000m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.Equal(0, await fixture.Db.Withdrawals.CountAsync());
        Assert.Equal(0, await fixture.Db.IdempotencyRecords.CountAsync());

        var retried = await fixture.Service.CreateAsync(request, key);
        var replayed = await fixture.Service.CreateAsync(request, key);

        Assert.False(retried.Replayed);
        Assert.True(replayed.Replayed);
        Assert.Equal(9000m, await fixture.BalanceAsync(fixture.AccountId));
    }

    /// <summary>驗證換帳戶時兩個帳戶同次保存失敗會整筆回復，不留下只加回或只扣款的狀態。</summary>
    [Fact]
    public async Task UpdateAtm_ChangeAccountFailure_RollsBackBothAccounts()
    {
        await using var fixture = await Fixture.CreateAsync();
        var target = await fixture.SeedAccountAsync(5000m);
        var created = await fixture.Service.CreateAsync(new CreateWithdrawalRequest
        {
            Kind = WithdrawalKind.Atm,
            Amount = 1000m,
            Date = new DateOnly(2026, 7, 1),
            BankAccountId = fixture.AccountId,
        }, Guid.NewGuid().ToString());
        fixture.Db.FailOnSaveNumber(1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.UpdateAsync(
            created.Withdrawal.Id,
            new UpdateWithdrawalRequest
            {
                Amount = 2000m,
                Date = new DateOnly(2026, 7, 1),
                BankAccountId = target,
            }));

        fixture.Db.DisableFailure();
        Assert.Equal(9000m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.Equal(5000m, await fixture.BalanceAsync(target));
        var stored = await fixture.Db.Withdrawals.AsNoTracking().SingleAsync();
        Assert.Equal(fixture.AccountId, stored.BankAccountId);
        Assert.Equal(1000m, stored.Amount);
    }

    /// <summary>驗證匯款在寫入關聯或回執任一步失敗時，帳戶、期款、關聯與回執都維持操作前狀態。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CreateTransfer_MidWriteFailure_LeavesNoPartialSettlement(int failingSave)
    {
        await using var fixture = await Fixture.CreateAsync();
        var paymentIds = await fixture.SeedPaymentsAsync(3000m, 4090m);
        fixture.Db.FailOnSaveNumber(failingSave);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CreateAsync(fixture.Transfer(paymentIds, 7090m), Guid.NewGuid().ToString()));

        fixture.Db.DisableFailure();
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(10000m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.All(await fixture.Db.InstallmentPayments.AsNoTracking().ToListAsync(), payment =>
        {
            Assert.False(payment.IsPaid);
            Assert.Null(payment.PaidDate);
        });
        Assert.Equal(0, await fixture.Db.WithdrawalPayments.CountAsync());
        Assert.Equal(0, await fixture.Db.Withdrawals.CountAsync());
        Assert.Equal(0, await fixture.Db.IdempotencyRecords.CountAsync());
    }

    /// <summary>驗證刪除匯款在移除紀錄時失敗，已釋放的關聯、期款狀態與退款全部回復。</summary>
    [Fact]
    public async Task DeleteTransfer_Failure_RestoresEverything()
    {
        await using var fixture = await Fixture.CreateAsync();
        var paymentIds = await fixture.SeedPaymentsAsync(3000m, 4090m);
        var created = await fixture.Service.CreateAsync(fixture.Transfer(paymentIds, 7090m), Guid.NewGuid().ToString());
        fixture.Db.FailOnSaveNumber(2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.DeleteAsync(created.Withdrawal.Id));

        fixture.Db.DisableFailure();
        Assert.Equal(2910m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.Equal(2, await fixture.Db.WithdrawalPayments.CountAsync());
        Assert.All(await fixture.Db.InstallmentPayments.AsNoTracking().ToListAsync(), payment =>
        {
            Assert.True(payment.IsPaid);
            Assert.Equal(new DateOnly(2026, 7, 10), payment.PaidDate);
        });
    }

    /// <summary>驗證未關聯匯款在保存紀錄或回執任一步失敗時不扣款也不留回執，同鍵重試只落帳一次。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CreateUnlinkedTransfer_MidWriteFailure_RollsBackAndAllowsRetry(int failingSave)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SeedPaymentsAsync(3000m);
        var key = Guid.NewGuid().ToString();
        fixture.Db.FailOnSaveNumber(failingSave);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.CreateAsync(fixture.UnlinkedTransfer(3000m), key));

        fixture.Db.DisableFailure();
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(10000m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.Equal(0, await fixture.Db.Withdrawals.CountAsync());
        Assert.Equal(0, await fixture.Db.IdempotencyRecords.CountAsync());

        var retried = await fixture.Service.CreateAsync(fixture.UnlinkedTransfer(3000m), key);
        var replayed = await fixture.Service.CreateAsync(fixture.UnlinkedTransfer(3000m), key);

        Assert.False(retried.Replayed);
        Assert.True(replayed.Replayed);
        Assert.Equal(7000m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.False((await fixture.Db.InstallmentPayments.AsNoTracking().SingleAsync()).IsPaid);
    }

    /// <summary>驗證刪除未關聯匯款在移除紀錄時失敗，已加回的退款一併回復且紀錄仍在。</summary>
    [Fact]
    public async Task DeleteUnlinkedTransfer_Failure_RollsBackRefund()
    {
        await using var fixture = await Fixture.CreateAsync();
        var created = await fixture.Service.CreateAsync(fixture.UnlinkedTransfer(3000m), Guid.NewGuid().ToString());
        fixture.Db.FailOnSaveNumber(2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.DeleteAsync(created.Withdrawal.Id));

        fixture.Db.DisableFailure();
        Assert.Equal(7000m, await fixture.BalanceAsync(fixture.AccountId));
        Assert.Equal(1, await fixture.Db.Withdrawals.CountAsync());
    }

    /// <summary>驗證兩個獨立連線同時以不同匯款搶同一期款時最多一筆成功，帳戶只扣一次且無部分結清。</summary>
    [Fact]
    public async Task ConcurrentTransfers_ForSamePayment_SettleAtMostOnce()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"withdrawal-race-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={databasePath}").Options;
        try
        {
            int accountId;
            int[] paymentIds;
            await using (var setup = new AppDbContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
                (accountId, paymentIds) = await SeedRaceAsync(setup);
            }

            var attempts = Enumerable.Range(0, 2).Select(async index =>
            {
                await using var db = new AppDbContext(options);
                var ids = index == 0 ? paymentIds : paymentIds.Take(1).ToArray();
                try
                {
                    await new WithdrawalCommandService(db).CreateAsync(new CreateWithdrawalRequest
                    {
                        Kind = WithdrawalKind.CardTransfer,
                        Amount = index == 0 ? 4000m : 3000m,
                        Date = new DateOnly(2026, 7, 10),
                        BankAccountId = accountId,
                        CardId = 1,
                        DueMonth = "2026-07",
                        InstallmentPaymentIds = [.. ids],
                        ExpectedSelectedTotal = index == 0 ? 4000m : 3000m,
                    }, Guid.NewGuid().ToString());
                    return true;
                }
                catch (FinancialCommandException exception) when (exception.StatusCode == 409)
                {
                    return false;
                }
            }).ToArray();
            var results = await Task.WhenAll(attempts);

            Assert.Single(results, succeeded => succeeded);
            await using var verify = new AppDbContext(options);
            var balance = (await verify.BankAccounts.SingleAsync()).Balance;
            var payments = await verify.InstallmentPayments.AsNoTracking().OrderBy(item => item.Id).ToListAsync();
            if (results[0])
            {
                Assert.Equal(6000m, balance);
                Assert.All(payments, payment => Assert.True(payment.IsPaid));
            }
            else
            {
                Assert.Equal(7000m, balance);
                Assert.True(payments[0].IsPaid);
                Assert.False(payments[1].IsPaid);
            }
            Assert.Equal(1, await verify.Withdrawals.CountAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    /// <summary>建立併發測試所需的帳戶、卡片與兩筆同月期款。</summary>
    private static async Task<(int AccountId, int[] PaymentIds)> SeedRaceAsync(AppDbContext db)
    {
        var account = new BankAccount { BankName = "銀行", AccountNumber = "12345", AccountType = "活期", Balance = 10000m };
        var card = new CreditCard { BankName = "卡片", LastFourDigits = "1234", StatementDay = 1, DueDay = 15 };
        db.AddRange(account, card);
        await db.SaveChangesAsync();
        var installment = new Installment
        {
            CardId = card.Id,
            TotalAmount = 4000m,
            Periods = 2,
            PerPeriod = 3000m,
            PurchaseDate = new DateOnly(2026, 6, 1),
            Payments =
            {
                new InstallmentPayment { Period = 1, Amount = 3000m, DueDate = new DateOnly(2026, 7, 15) },
                new InstallmentPayment { Period = 2, Amount = 1000m, DueDate = new DateOnly(2026, 7, 15) },
            },
        };
        db.Installments.Add(installment);
        await db.SaveChangesAsync();
        return (account.Id, installment.Payments.OrderBy(item => item.Period).Select(item => item.Id).ToArray());
    }

    /// <summary>提供可注入保存失敗的資料庫、命令服務與種子資料。</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        /// <summary>保存 fixture 的連線、context 與預設帳戶。</summary>
        private Fixture(SqliteConnection connection, FailingAppDbContext db, int accountId, int cardId)
        {
            _connection = connection;
            Db = db;
            AccountId = accountId;
            CardId = cardId;
            Service = new WithdrawalCommandService(db);
        }

        public FailingAppDbContext Db { get; }
        public WithdrawalCommandService Service { get; }
        public int AccountId { get; }
        public int CardId { get; }

        /// <summary>建立含 10,000 元 TWD 帳戶與一張信用卡的隔離資料庫。</summary>
        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new FailingAppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            var account = new BankAccount { BankName = "銀行", AccountNumber = "12345", AccountType = "活期", Balance = 10000m };
            var card = new CreditCard { BankName = "卡片", LastFourDigits = "1234", StatementDay = 1, DueDay = 15 };
            db.AddRange(account, card);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new Fixture(connection, db, account.Id, card.Id);
        }

        /// <summary>新增帳戶並回傳識別碼。</summary>
        public async Task<int> SeedAccountAsync(decimal balance)
        {
            var account = new BankAccount { BankName = "銀行二", AccountNumber = "54321", AccountType = "活期", Balance = balance };
            Db.BankAccounts.Add(account);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return account.Id;
        }

        /// <summary>新增同卡七月到期的期款並回傳識別碼。</summary>
        public async Task<int[]> SeedPaymentsAsync(params decimal[] amounts)
        {
            var installment = new Installment
            {
                CardId = CardId,
                TotalAmount = amounts.Sum(),
                Periods = amounts.Length,
                PerPeriod = amounts[0],
                PurchaseDate = new DateOnly(2026, 6, 1),
            };
            for (var index = 0; index < amounts.Length; index++)
                installment.Payments.Add(new InstallmentPayment { Period = index + 1, Amount = amounts[index], DueDate = new DateOnly(2026, 7, 15) });
            Db.Installments.Add(installment);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return installment.Payments.Select(item => item.Id).ToArray();
        }

        /// <summary>建立實付等於合計的匯款命令。</summary>
        public CreateWithdrawalRequest Transfer(int[] paymentIds, decimal total)
            => new()
            {
                Kind = WithdrawalKind.CardTransfer,
                Amount = total,
                Date = new DateOnly(2026, 7, 10),
                BankAccountId = AccountId,
                CardId = CardId,
                DueMonth = "2026-07",
                InstallmentPaymentIds = [.. paymentIds],
                ExpectedSelectedTotal = total,
            };

        /// <summary>建立明確不關聯期款的匯款命令。</summary>
        public CreateWithdrawalRequest UnlinkedTransfer(decimal amount)
            => new()
            {
                Kind = WithdrawalKind.CardTransfer,
                Amount = amount,
                Date = new DateOnly(2026, 7, 10),
                BankAccountId = AccountId,
                CardId = CardId,
                DueMonth = "2026-07",
                InstallmentPaymentIds = [],
            };

        /// <summary>以不追蹤查詢讀取帳戶餘額。</summary>
        public Task<decimal> BalanceAsync(int accountId)
            => Db.BankAccounts.AsNoTracking().Where(item => item.Id == accountId).Select(item => item.Balance).SingleAsync();

        /// <summary>釋放 context 與連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>可在指定第幾次 SaveChanges 前注入持久化失敗的 context。</summary>
    private sealed class FailingAppDbContext : AppDbContext
    {
        private int _saveCount;
        private int? _failOnSave;

        /// <summary>建立可注入失敗的 context。</summary>
        public FailingAppDbContext(DbContextOptions<AppDbContext> options)
            : base(options)
        {
        }

        /// <summary>指定在第幾次保存前拋出失敗。</summary>
        public void FailOnSaveNumber(int saveNumber)
        {
            _saveCount = 0;
            _failOnSave = saveNumber;
        }

        /// <summary>關閉失敗注入。</summary>
        public void DisableFailure()
        {
            _saveCount = 0;
            _failOnSave = null;
        }

        /// <summary>在指定寫入邊界注入測試例外。</summary>
        public override async Task<int> SaveChangesAsync(
            bool acceptAllChangesOnSuccess,
            CancellationToken cancellationToken = default)
        {
            _saveCount++;
            if (_failOnSave == _saveCount)
                throw new InvalidOperationException("Injected persistence failure");
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
    }
}
