namespace VyshMarket.Common;

public interface IOrderEvent
{
    Guid EventId { get; }
    Guid OrderId { get; }
}

public sealed record PaymentRequested(Guid EventId, Guid OrderId, string UserId, long Kopecks) : IOrderEvent;
public sealed record PaymentResult(Guid EventId, Guid OrderId, bool Paid, string? Reason) : IOrderEvent;

public static class Streams
{
    public const string Requests = "payment.requests";
    public const string Results = "payment.results";
}

public sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public static class Money
{
    public static long ToKopecks(decimal amount)
    {
        if (amount <= 0 || amount > 9_999_999_999.99m || decimal.Round(amount, 2) != amount)
            throw new ApiError(400, "Amount must be positive, at most 9999999999.99, with up to two fractional digits.");
        return (long)(amount * 100);
    }
}
