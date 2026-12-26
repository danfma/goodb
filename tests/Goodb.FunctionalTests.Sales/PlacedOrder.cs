namespace Goodb.FunctionalTests.Sales;

/// <summary>An order as the sales domain sees it, with who buys and what was bought.</summary>
public sealed record PlacedOrder(
    Guid Id,
    Buyer Buyer,
    IReadOnlySet<OrderLine> Lines,
    IReadOnlyList<Payment> Payments
)
{
    public decimal Total => Lines.Sum(x => x.Quantity * x.UnitPrice);

    public decimal Outstanding => Total - Payments.Sum(x => x.Amount);
}

public sealed record Buyer(Guid Id, string Name);

public sealed record OrderLine(Guid Id, string Product, int Quantity, decimal UnitPrice);

public sealed record Payment(int Sequence, decimal Amount);
