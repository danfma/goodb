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
    /// Whether this change reads or writes table rows directly (data statement or column fill), so PostgreSQL must
    /// disable <c>row_security</c> while it runs (082).
    /// </summary>
    public virtual bool TouchesRows => false;

    /// <summary>
    /// The database schemas that it names, or whose tables it changes. Each change says it, for the schema of the
    /// history is one that none may name.
    /// </summary>
    public abstract IEnumerable<string> Schemas { get; }
}

/// <summary>
/// A <c>drop</c> that a migration says and whose SQL a person wrote: it runs nothing, and what it deletes has to be
/// allowed all the same.
/// </summary>
internal sealed class DropStated : DatabaseChange
{
    private readonly string _what;

    public DropStated(string what)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);

        _what = what;
    }

    public override string Deletes => _what;

    // Its SQL is what a person wrote, which is not read.
    public override IEnumerable<string> Schemas => [];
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
