namespace Goodb.Benchmarks.FirstCall;

public class Product
{
    public virtual Guid Id { get; set; }

    public virtual string Name { get; set; } = "";

    public virtual string Category { get; set; } = "";

    public virtual decimal Price { get; set; }

    public virtual int Quantity { get; set; }
}
