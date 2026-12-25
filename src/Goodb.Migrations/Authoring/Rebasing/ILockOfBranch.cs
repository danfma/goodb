namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>The lock of another branch, or why there is none to read: one of the two, never both or neither.</summary>
internal sealed record BranchLock
{
    private BranchLock(string? text, string? problem)
    {
        Text = text;
        Problem = problem;
    }

    /// <summary>The text of its <c>migrations.lock</c>, or null.</summary>
    public string? Text { get; }

    /// <summary>Why there is no text, or null.</summary>
    public string? Problem { get; }

    public static BranchLock Of(string text) => new(text, problem: null);

    public static BranchLock Missing(string problem) => new(text: null, problem);
}

/// <summary>Gives the lock that another branch has for a directory of migrations.</summary>
internal interface ILockOfBranch
{
    /// <summary>The lock of that branch.</summary>
    BranchLock Read(BranchName branch);

    /// <summary>The lock of the default branch.</summary>
    BranchLock ReadDefault();
}
