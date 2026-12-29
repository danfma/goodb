namespace Goodb.Benchmarks.PostgreSql.Peers;

// The entities that EF Core and NHibernate map, and that Dapper.AOT fills. Members are virtual because
// NHibernate's proxies require it.

public class ProductRow
{
    public virtual Guid Id { get; set; }

    public virtual string Name { get; set; } = "";

    public virtual string Category { get; set; } = "";

    public virtual decimal Price { get; set; }

    public virtual int Quantity { get; set; }
}

public class AuthorRow
{
    public virtual Guid Id { get; set; }

    public virtual string Name { get; set; } = "";
}

public class PostRow
{
    public virtual Guid Id { get; set; }

    public virtual string Title { get; set; } = "";

    public virtual string Category { get; set; } = "";

    public virtual Guid AuthorId { get; set; }

    public virtual AuthorRow? Author { get; set; }

    public virtual IList<TagRow> Tags { get; set; } = [];

    public virtual IList<CommentRow> Comments { get; set; } = [];
}

public class TagRow
{
    public virtual Guid Id { get; set; }

    public virtual string Label { get; set; } = "";

    public virtual Guid PostId { get; set; }
}

public class CommentRow
{
    public virtual Guid Id { get; set; }

    public virtual string Body { get; set; } = "";

    public virtual int Score { get; set; }

    public virtual DateTime CreatedAt { get; set; }

    public virtual Guid PostId { get; set; }

    public virtual PostRow? Post { get; set; }

    public virtual Guid AuthorId { get; set; }

    public virtual AuthorRow? Author { get; set; }
}

/// <summary>The members of the wide table that the projected read needs.</summary>
public class DocumentRow
{
    public virtual Guid Id { get; set; }

    public virtual string Category { get; set; } = "";

    public virtual string Title { get; set; } = "";

    public virtual int Views { get; set; }
}
