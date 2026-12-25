using System.Collections.Generic;
using Goodb.Migrations.Authoring.Files;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>One change to the directory of migrations, which is made whole or not at all.</summary>
internal abstract record DirectoryChange
{
    public abstract void ApplyTo(MigrationDirectory directory);
}

internal sealed record MigrationRenaming(MigrationFileName From, MigrationFileName To)
    : DirectoryChange
{
    public override void ApplyTo(MigrationDirectory directory) => directory.Rename(From, To);
}

internal sealed record LockWriting(string Text) : DirectoryChange
{
    public override void ApplyTo(MigrationDirectory directory) => directory.WriteLock(Text);
}

/// <summary>A rebase that has been judged and not yet written.</summary>
/// <param name="Result">What there will be to tell once the changes are made.</param>
/// <param name="Changes">
/// In the order they have to be made: after each one, the same rebase asked again gives the rest of them.
/// </param>
internal sealed record RebasePlan(RebaseResult Result, IReadOnlyList<DirectoryChange> Changes)
{
    public static RebasePlan Refused(RebaseResult result) => new(result, []);
}
