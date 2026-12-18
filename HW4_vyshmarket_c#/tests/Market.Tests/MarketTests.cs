using System.Text.Json;
using Microsoft.Data.Sqlite;
using VyshMarket.Common;
using VyshMarket.Orders;
using VyshMarket.Payments;
using Xunit;

namespace VyshMarket.Tests;

public sealed class MarketTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vyshmarket-").FullName;
    private readonly Database ordersDb;
    private readonly Database paymentsDb;
    private readonly OrderStore orders;
    private readonly Wallets wallets;

    public MarketTests()
    {
        ordersDb = new Database(Path.Combine(root, "orders.db"));
        paymentsDb = new Database(Path.Combine(root, "payments.db"));
        orders = new OrderStore(ordersDb);
        wallets = new Wallets(paymentsDb);
        orders.Initialize();
        wallets.Initialize();
    }

    private static PaymentRequested Request(long kopecks = 100) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "alice", kopecks);

    [Fact]
    public void FullCycleChargesOnceEvenForNewEventId()
    {
        wallets.Create("alice");
        wallets.Deposit("alice", 10);
        var order = orders.Create("alice", new(3.21m, "Кружка"));
        Assert.Equal("NEW", order.Status);
        var request = JsonSerializer.Deserialize<PaymentRequested>(Assert.Single(ordersDb.Pending()).Payload)!;
        wallets.Charge(request);
        wallets.Charge(request);
        wallets.Charge(request with { EventId = Guid.NewGuid() });
        var result = JsonSerializer.Deserialize<PaymentResult>(Assert.Single(paymentsDb.Pending()).Payload)!;
        orders.Apply(result);
        orders.Apply(result);
        Assert.Equal("FINISHED", orders.Get("alice", order.Id).Status);
        Assert.Equal(6.79m, wallets.Balance("alice").Balance);
    }

    [Theory]
    [InlineData(true, "INSUFFICIENT_FUNDS")]
    [InlineData(false, "ACCOUNT_NOT_FOUND")]
    public void RejectedOrderStaysRejectedAfterDeposit(bool exists, string reason)
    {
        if (exists) wallets.Create("alice");
        var order = orders.Create("alice", new(1, "Открытка"));
        var request = Request() with { OrderId = order.Id };
        wallets.Charge(request);
        if (!exists) wallets.Create("alice");
        wallets.Deposit("alice", 20);
        wallets.Charge(request with { EventId = Guid.NewGuid() });
        var result = JsonSerializer.Deserialize<PaymentResult>(Assert.Single(paymentsDb.Pending()).Payload)!;
        orders.Apply(result);
        Assert.Equal("CANCELLED", orders.Get("alice", order.Id).Status);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(20, wallets.Balance("alice").Balance);
    }

    [Fact]
    public void CompetingOrdersCannotOverdrawAccount()
    {
        wallets.Create("alice");
        wallets.Deposit("alice", 7);
        Parallel.For(0, 20, _ => wallets.Charge(Request()));
        int paid = paymentsDb.Pending().Count(item => JsonSerializer.Deserialize<PaymentResult>(item.Payload)!.Paid);
        Assert.Equal(7, paid);
        Assert.Equal(20, paymentsDb.Pending().Count);
        Assert.Equal(0, wallets.Balance("alice").Balance);
    }

    [Fact]
    public void ConcurrentCreditsAndDebitsPreserveEveryKopeck()
    {
        wallets.Create("alice");
        wallets.Deposit("alice", 20);
        Parallel.For(0, 40, i =>
        {
            if (i % 2 == 0) wallets.Charge(Request());
            else wallets.Deposit("alice", 1.01m);
        });
        Assert.Equal(20.20m, wallets.Balance("alice").Balance);
    }

    [Fact]
    public void RollbackRestoresBalanceAndLetsSameMessageRetry()
    {
        wallets.Create("alice");
        wallets.Deposit("alice", 2);
        var request = Request();
        paymentsDb.Write(tx => tx.Execute("""
            CREATE TRIGGER fail_publish BEFORE INSERT ON outbox
            BEGIN SELECT RAISE(ABORT,'simulated failure'); END
            """));
        Assert.Throws<SqliteException>(() => wallets.Charge(request));
        Assert.Equal(2, wallets.Balance("alice").Balance);
        Assert.Empty(paymentsDb.Pending());
        paymentsDb.Write(tx => tx.Execute("DROP TRIGGER fail_publish"));
        wallets.Charge(request);
        Assert.Equal(1, wallets.Balance("alice").Balance);
        Assert.Single(paymentsDb.Pending());
    }

    [Fact]
    public void OrderAndRequestRollbackTogether()
    {
        ordersDb.Write(tx => tx.Execute("""
            CREATE TRIGGER fail_publish BEFORE INSERT ON outbox
            BEGIN SELECT RAISE(ABORT,'simulated failure'); END
            """));
        Assert.Throws<SqliteException>(() => orders.Create("alice", new(1, "Заказ")));
        Assert.Empty(orders.List("alice"));
        Assert.Empty(ordersDb.Pending());
    }

    [Fact]
    public void AnotherUserCannotReadOrder()
    {
        var order = orders.Create("alice", new(5, "Худи"));
        Assert.Empty(orders.List("bob"));
        Assert.Equal(404, Assert.Throws<ApiError>(() => orders.Get("bob", order.Id)).Status);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.01")]
    [InlineData("0.001")]
    [InlineData("10000000000")]
    public void RejectsInvalidAmount(string value) =>
        Assert.Equal(400, Assert.Throws<ApiError>(() => Money.ToKopecks(
            decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture))).Status);

    [Fact]
    public void DuplicateAccountAndMissingBalanceAreReported()
    {
        Assert.Equal(404, Assert.Throws<ApiError>(() => wallets.Balance("alice")).Status);
        Assert.Equal(404, Assert.Throws<ApiError>(() => wallets.Deposit("alice", 1)).Status);
        wallets.Create("alice");
        Assert.Equal(409, Assert.Throws<ApiError>(() => wallets.Create("alice")).Status);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(root, true);
    }
}
