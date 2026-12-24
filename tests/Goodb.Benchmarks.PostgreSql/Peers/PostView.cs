namespace Goodb.Benchmarks.PostgreSql.Peers;

/// <summary>The nested result the peers build: the same members Goodb's shape returns.</summary>
public sealed record PostView(string Title, List<CommentView> Comments);

/// <summary>A comment inside a <see cref="PostView"/>.</summary>
public sealed record CommentView(string Body, int Score);
