namespace Goodb.Migrations.Changes;

/// <summary>
/// One change of a database, over the tables that the lowering gives, neutral of any dialect (031, piece G). A change
/// that cannot stand refuses to be constructed.
/// </summary>
internal abstract class DatabaseChange
{
    /// <summary>What it deletes, with its data, as a person reads it; <see langword="null"/> when nothing.</summary>
    public virtual string? Deletes => null;

    /// <summary>
    /// The database schemas that it names, or whose tables it changes. A <c>sql</c> block names none: what it does is
    /// not read.
    /// </summary>
    public virtual IEnumerable<string> Schemas => [];
}

/// <summary>The statement of a migration file that a change comes from, as an error names it.</summary>
internal readonly record struct StatementSource
{
    private StatementSource(string value) => Value = value;

    public string Value { get; }

    public static StatementSource From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return new StatementSource(value);
    }

    public override string ToString() => Value;

    public static implicit operator string(StatementSource self) => self.Value;
}

/// <summary>A change, and the statement that asks for it.</summary>
internal sealed record SourcedChange(DatabaseChange Change, StatementSource Source);
