namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>
/// The lock of another branch, or why there is none to read: the text with where it came from, or the problem.
/// </summary>
internal sealed record BranchLock
{
    private BranchLock(string? text, string? origin, string? problem)
    {
        Text = text;
        Origin = origin;
        Problem = problem;
    }

    /// <summary>The text of its <c>migrations.lock</c>, or null.</summary>
    public string? Text { get; }

    /// <summary>
    /// Where the text is from, as <c>branch:path</c>, which what is wrong with it is told of; null without a text.
    /// </summary>
    public string? Origin { get; }

    /// <summary>Why there is no text, or null.</summary>
    public string? Problem { get; }

    public static BranchLock Of(string text, string origin) => new(text, origin, problem: null);

    public static BranchLock Missing(string problem) => new(text: null, origin: null, problem);
}

/// <summary>Gives the lock that another branch has for a directory of migrations.</summary>
internal interface ILockOfBranch
{
    /// <summary>The lock of that branch.</summary>
    ValueTask<BranchLock> ReadAsync(BranchName branch, CancellationToken cancellationToken);

    /// <summary>The lock of the default branch.</summary>
    ValueTask<BranchLock> ReadDefaultAsync(CancellationToken cancellationToken);
}
