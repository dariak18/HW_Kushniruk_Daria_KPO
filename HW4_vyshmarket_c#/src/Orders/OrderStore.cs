using Microsoft.Data.Sqlite;
using VyshMarket.Common;

namespace VyshMarket.Orders;

public sealed record CreateOrder(decimal Amount, string? Description);
public sealed record Order(Guid Id, string UserId, decimal Amount, string Description, string Status, string? Reason);

public sealed class OrderStore(Database db)
{
    public void Initialize() => db.Initialize("""
        CREATE TABLE IF NOT EXISTS orders (
            id TEXT PRIMARY KEY, user_id TEXT NOT NULL, kopecks INTEGER NOT NULL CHECK(kopecks>0),
            description TEXT NOT NULL, status TEXT NOT NULL CHECK(status IN ('NEW','FINISHED','CANCELLED')),
            reason TEXT
        );
        CREATE INDEX IF NOT EXISTS orders_by_user ON orders(user_id);
        """);

    public Order Create(string user, CreateOrder input)
    {
        long kopecks = Money.ToKopecks(input.Amount);
        if (string.IsNullOrWhiteSpace(input.Description) || input.Description.Length > 500)
            throw new ApiError(400, "Description must contain 1–500 characters.");
        var order = new Order(Guid.NewGuid(), user, input.Amount, input.Description.Trim(), "NEW", null);
        db.Write(tx =>
        {
            tx.Execute("""
                INSERT INTO orders(id,user_id,kopecks,description,status) VALUES ($1,$2,$3,$4,'NEW')
                """, order.Id.ToString(), user, kopecks, order.Description);
            tx.Enqueue(new PaymentRequested(Guid.NewGuid(), order.Id, user, kopecks));
        });
        return order;
    }

    private const string Select = "SELECT id,user_id,kopecks,description,status,reason FROM orders";
    private static Order Map(SqliteDataReader row) => new(Guid.Parse(row.GetString(0)), row.GetString(1),
        row.GetInt64(2) / 100m, row.GetString(3), row.GetString(4), row.IsDBNull(5) ? null : row.GetString(5));

    public List<Order> List(string user) => db.Read(tx => tx.Query(
        Select + " WHERE user_id=$1 ORDER BY rowid DESC", Map, user));

    public Order Get(string user, Guid id) => db.Read(tx => tx.Query(
        Select + " WHERE id=$1 AND user_id=$2", Map, id.ToString(), user).SingleOrDefault())
        ?? throw new ApiError(404, "Order not found.");

    public void Apply(PaymentResult result) => db.Write(tx =>
    {
        if (tx.Receive(result))
            tx.Execute("UPDATE orders SET status=$1,reason=$2 WHERE id=$3 AND status='NEW'",
                result.Paid ? "FINISHED" : "CANCELLED", result.Reason, result.OrderId.ToString());
    });
}
