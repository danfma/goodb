namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>
/// A branch or a commit, as a person names it. It does not start with <c>-</c>, which a program that is given it would
/// read as an option.
/// </summary>
internal readonly record struct BranchName
{
    private BranchName(string value) => Value = value;

    public string Value { get; }

    /// <summary>Null when the text cannot be the name of a branch.</summary>
    public static BranchName? From(string text) =>
        string.IsNullOrWhiteSpace(text) || text.StartsWith('-') ? null : new BranchName(text);

    public override string ToString() => Value;

    public static implicit operator string(BranchName self) => self.Value;
}
