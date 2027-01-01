using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// What the indexes of a table mean for a unique constraint that it lacks: which one PostgreSQL makes the constraint
/// without building it again, and what holds the name that the constraint is to have.
/// </summary>
internal sealed class UniqueOverIndex
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private readonly TableRef _table;
    private readonly ConstraintDef _constraint;
    private readonly string _name;
    private readonly IReadOnlyList<string> _holders;

    /// <param name="table">The table that lacks the constraint.</param>
    /// <param name="constraint">The declared constraint.</param>
    /// <param name="dropped">The constraint of the table that the same statement drops, or null.</param>
    /// <param name="actual">What the database has of the table.</param>
    public UniqueOverIndex(
        PhysicalTable table,
        ConstraintDef constraint,
        string? dropped,
        FoundTableConstraints actual
    )
    {
        _table = table.Table;
        _constraint = constraint;
        _name = ConstraintNames.AsStored(constraint.Name);

        // One that the schema declares as an index has to stay one.
        var declared = PostgreSqlTranslation
            .Instance.IndexesKept(table)
            .Select(x => ConstraintNames.AsStored(x.Name))
            .ToHashSet(StringComparer.Ordinal);

        Serving = actual
            .Relations.Where(x =>
                x.IsOnTable && !declared.Contains(x.Name) && Differences(x).Count == 0
            )
            .OrderByDescending(x => x.Name == _name)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .FirstOrDefault();

        // A constraint of the table that has no index holds the name as well, among those of the table alone.
        _holders =
        [
            .. actual
                .Relations.Where(x =>
                    x.Name == _name
                    && x != Serving
                    && !(x.IsOnTable && x.Constraint is not null && x.Constraint == dropped)
                )
                .Select(SaidOf),
            .. actual.Checks.Where(x => x.Name == _name).Select(_ => "a check of this table"),
            .. actual
                .ForeignKeys.Where(x => x.Name == _name)
                .Select(_ => "a foreign key of this table"),
        ];
    }

    /// <summary>The index that PostgreSQL makes the declared constraint, or null.</summary>
    public FoundNamedRelation? Serving { get; }

    /// <summary>What is said before the statement; empty where there is nothing to say.</summary>
    public string Explanation => SaidOfHolders() + SaidOfServing();

    private string SaidOfHolders() =>
        _holders.Count == 0
            ? string.Empty
            : $"The name {Renderer.Quote(_name)} is taken by {string.Join(", and by ", _holders)}. "
                + "Rename what holds it, or take it away where nothing needs it, before the statement, which fails until then. ";

    private string SaidOf(FoundNamedRelation holder) =>
        holder switch
        {
            { Index: null } => $"{QualifiedOf(_name)}, which is no index",
            { IsOnTable: false } => $"an index of {QualifiedOf(holder.Table)}",
            _ =>
                $"an index of this table that is not this constraint: {string.Join("; ", Differences(holder))}",
        };

    private string SaidOfServing()
    {
        if (Serving is null)
        {
            return string.Empty;
        }

        var said =
            $"Its unique index {Renderer.Quote(Serving.Name)} is over these columns, and becomes the constraint "
            + "without being built again";

        return Serving.Name == _name
            ? $"{said}. "
            : $"{said}; PostgreSQL gives it the name {Renderer.Quote(_name)}. ";
    }

    private List<string> Differences(FoundNamedRelation relation)
    {
        if (relation.Index is not { } index)
        {
            return ["it is no index"];
        }

        var differences = new List<string>();

        if (relation.Constraint is { } owner)
        {
            differences.Add($"it is that of the constraint {Renderer.Quote(owner)}");
        }

        if (relation.IsOfPartitions)
        {
            differences.Add("it is that of a partitioned table, or a part of one");
        }

        differences.AddRange(
            IndexAgreement.Differences(
                Declared(),
                index,
                "btree",
                ConstraintNames.AsStored,
                StringComparer.Ordinal,
                Renderer
            )
        );

        if (differences.Count == 0 && !relation.HasPlainKey)
        {
            differences.Add("it has an operator class that is not the default one of the column");
        }

        return differences;
    }

    private IndexDef Declared() =>
        new(
            _constraint.Name,
            new([.. _constraint.Columns.Select(x => new IndexColumn(x, Descending: false))]),
            IsUnique: true,
            Condition: null
        );

    private string QualifiedOf(string name) =>
        Renderer.QualifyTable(new TableRef(_table.Schema, name));
}
