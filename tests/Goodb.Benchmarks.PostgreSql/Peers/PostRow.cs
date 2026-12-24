namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>A post with its comments, as EF Core maps it.</summary>
public sealed class PostRow
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public List<CommentRow> Comments { get; set; } = [];
}
