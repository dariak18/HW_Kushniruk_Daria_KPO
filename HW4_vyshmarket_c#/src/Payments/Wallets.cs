using VyshMarket.Common;

namespace VyshMarket.Payments;

public sealed record TopUp(decimal Amount);
public sealed record Account(string UserId, decimal Balance);

public sealed class Wallets(Database db)
{
    public void Initialize() => db.Initialize("""
        CREATE TABLE IF NOT EXISTS accounts (
            user_id TEXT PRIMARY KEY,
            balance INTEGER NOT NULL DEFAULT 0 CHECK(typeof(balance)='integer' AND balance>=0)
        );
        CREATE TABLE IF NOT EXISTS decisions (
            order_id TEXT PRIMARY KEY, paid INTEGER NOT NULL, reason TEXT
        );
        """);

    public Account Create(string user) => db.Write(tx =>
    {
        if (tx.Execute("INSERT INTO accounts(user_id) VALUES ($1) ON CONFLICT DO NOTHING", user) == 0)
            throw new ApiError(409, "Account already exists.");
        return new Account(user, 0);
    });

    private static Account ReadBalance(Session tx, string user) => tx.Query(
        "SELECT balance FROM accounts WHERE user_id=$1", row => new Account(user, row.GetInt64(0) / 100m),
        user).SingleOrDefault() ?? throw new ApiError(404, "Account not found.");

    public Account Balance(string user) => db.Read(tx => ReadBalance(tx, user));

    public Account Deposit(string user, decimal amount)
    {
        long kopecks = Money.ToKopecks(amount);
        return db.Write(tx =>
        {
            int changed = tx.Execute("""
                UPDATE accounts SET balance=balance+$1 WHERE user_id=$2 AND balance<=$3
                """, kopecks, user, long.MaxValue - kopecks);
            var account = ReadBalance(tx, user);
            if (changed == 0) throw new ApiError(409, "Balance limit exceeded.");
            return account;
        });
    }

    public void Charge(PaymentRequested request)
    {
        if (request.Kopecks <= 0) throw new ArgumentOutOfRangeException(nameof(request));
        db.Write(tx =>
        {
            if (!tx.Receive(request)) return;
            var order = request.OrderId.ToString();
            // Проверяем заказ на случай повторной доставки с новым идентификатором события
            if (tx.Query("SELECT 1 FROM decisions WHERE order_id=$1", r => r.GetInt32(0), order).Count > 0)
                return;
            bool paid = tx.Execute("""
                UPDATE accounts SET balance=balance-$1 WHERE user_id=$2 AND balance>=$1
                """, request.Kopecks, request.UserId) == 1;
            string? reason = null;
            if (!paid)
            {
                bool exists = tx.Query("SELECT 1 FROM accounts WHERE user_id=$1",
                    r => r.GetInt32(0), request.UserId).Count > 0;
                reason = exists ? "INSUFFICIENT_FUNDS" : "ACCOUNT_NOT_FOUND";
            }
            tx.Execute("INSERT INTO decisions(order_id,paid,reason) VALUES ($1,$2,$3)", order, paid, reason);
            tx.Enqueue(new PaymentResult(Guid.NewGuid(), request.OrderId, paid, reason));
        });
    }
}
