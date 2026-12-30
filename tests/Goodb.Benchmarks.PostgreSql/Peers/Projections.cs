namespace Goodb.Benchmarks.PostgreSql.Peers;

// Projections built by Dapper.AOT and EF Core: the same members that Goodb's generated shapes have, plus flat row
// types that Dapper.AOT intercepts without multi-mapping or QueryMultiple.

public sealed record PostView(string Title, List<CommentView> Comments);

public sealed record CommentView(string Body, int Score);

public sealed record NameView(string Name);

public sealed record TagView(string Label);

public sealed record SignedCommentView(string Body, int Score, NameView Author);

public sealed record DeepPostView(
    string Title,
    NameView Author,
    List<TagView> Tags,
    List<SignedCommentView> Comments
);

public sealed record TopPostView(
    string Title,
    List<CommentView> Latest,
    int Count,
    double? Average
);

public sealed record DocumentLine(string Title, int Views);

public sealed class FlatPostCommentRow
{
    public Guid PostId { get; set; }

    public string Title { get; set; } = "";

    public string? Body { get; set; }

    public int Score { get; set; }
}

public sealed class PostSummaryRow
{
    public Guid Id { get; set; }

    public string Title { get; set; } = "";
}

public sealed class PostAuthorRow
{
    public Guid Id { get; set; }

    public string Title { get; set; } = "";

    public string AuthorName { get; set; } = "";
}

public sealed class PostTagRow
{
    public Guid PostId { get; set; }

    public string Label { get; set; } = "";
}

public sealed class PostCommentRow
{
    public Guid PostId { get; set; }

    public string Body { get; set; } = "";

    public int Score { get; set; }
}

public sealed class SignedPostCommentRow
{
    public Guid PostId { get; set; }

    public string Body { get; set; } = "";

    public int Score { get; set; }

    public string AuthorName { get; set; } = "";
}

public sealed class FlatDeepRow
{
    public Guid PostId { get; set; }

    public string Title { get; set; } = "";

    public string AuthorName { get; set; } = "";

    public Guid? TagId { get; set; }

    public string? Label { get; set; }

    public Guid? CommentId { get; set; }

    public string? Body { get; set; }

    public int? Score { get; set; }

    public string? CommentAuthorName { get; set; }
}

public sealed class FlatTopCommentRow
{
    public Guid PostId { get; set; }

    public string Title { get; set; } = "";

    public int Total { get; set; }

    public double? Average { get; set; }

    public string? Body { get; set; }

    public int Score { get; set; }
}
