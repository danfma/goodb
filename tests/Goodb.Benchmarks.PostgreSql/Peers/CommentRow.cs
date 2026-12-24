namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>A comment of a post, as EF Core maps it.</summary>
public sealed class CommentRow
{
    public Guid Id { get; set; }
    public string Body { get; set; } = "";
    public int Score { get; set; }
    public Guid PostId { get; set; }
}
