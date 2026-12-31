using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>What is looked for among the indexes of a database, as a message calls it.</summary>
internal readonly record struct SoughtKind
{
    private readonly string _noun;

    private SoughtKind(string noun) => _noun = noun;

    public static SoughtKind Index { get; } = new("index");

    /// <summary>The rule of a period (108), which PostgreSQL has as a constraint and its index.</summary>
    public static SoughtKind Constraint { get; } = new("constraint");

    public static SoughtKind Of(IndexDef index) => index.Period is null ? Index : Constraint;

    public override string ToString() => _noun;
}
