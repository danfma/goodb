namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>The lock of another branch, or why there is none to read.</summary>
/// <param name="Text">The text of its <c>migrations.lock</c>, or null.</param>
/// <param name="Problem">Why there is no text, or null.</param>
internal sealed record BranchLock(string? Text, string? Problem)
{
    public static BranchLock Of(string text) => new(text, Problem: null);

    public static BranchLock Missing(string problem) => new(Text: null, problem);
}

/// <summary>Gives the lock that another branch has for a directory of migrations.</summary>
internal interface ILockOfBranch
{
    /// <summary>The lock of <paramref name="branch"/>, or of the default branch when null.</summary>
    BranchLock Read(string? branch);
}
