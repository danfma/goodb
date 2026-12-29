namespace Goodb.Benchmarks.Peers;

/// <summary>
/// Plain POCO used by Dapper.AOT, EF Core and NHibernate — no Goodb types (the projection boundary). Property names
/// match the columns Goodb's generator creates so convention-based mapping works. Members are virtual because
/// NHibernate's proxies require it. Bound to the same SQLite table Goodb owns (it emits the DDL); these never define
/// schema.
/// </summary>
public class Product
{
    public virtual Guid Id { get; set; }

    public virtual string Name { get; set; } = "";

    public virtual string Category { get; set; } = "";

    public virtual decimal Price { get; set; }

    public virtual int Quantity { get; set; }
}
