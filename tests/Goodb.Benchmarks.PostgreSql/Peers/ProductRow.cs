namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>A product as Dapper, EF Core and plain Npgsql materialize it.</summary>
public sealed class ProductRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public decimal Price { get; set; }
    public int Quantity { get; set; }
}
