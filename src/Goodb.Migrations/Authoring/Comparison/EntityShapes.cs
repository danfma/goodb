using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>Takes the shape of an entity from the table that the generator lowers it to.</summary>
internal static class EntityShapes
{
    /// <param name="entity">An entity that passed the rules of a schema.</param>
    /// <param name="module">The name of its module.</param>
    /// <param name="moduleSchema">The database schema of the module.</param>
    /// <param name="declared">The entities that its references reach.</param>
    /// <param name="convention">The naming convention.</param>
    public static EntityShape Of(
        EntityModel entity,
        string module,
        string moduleSchema,
        IReadOnlyList<EntityModel> declared,
        NamingConvention convention
    )
    {
        var table = TableLowering.BuildCreateTable(
            entity,
            moduleSchema,
            convention,
            declared,
            EntityColumns.KeyTypes(declared)
        );

        var members = table
            .Columns.Where(x => x.Member is not null)
            .Select(x => MemberOf(entity, x))
            .ToList();

        var byColumn = members.ToDictionary(x => x.Column, x => x.Name);
        var constraints = Constraints(entity, table, byColumn, convention).ToList();

        return new EntityShape(
            module,
            entity,
            table.Table,
            SqliteRenderer.TableName(table.Table),
            members,
            constraints
        );
    }

    private static MemberShape MemberOf(EntityModel entity, ColumnDef column)
    {
        var name = column.Member!;
        var reference = entity.References.FirstOrDefault(x => x.Name == name);
        var property = entity.Properties.FirstOrDefault(x => x.Name == name);

        return new MemberShape(
            name,
            column.Name,
            reference?.TargetEntity ?? property!.DslType,
            reference is not null,
            !column.NotNull,
            column.Default,
            column.IsGenerated,
            property?.IsConcurrency ?? false
        );
    }

    private static IEnumerable<ComparedConstraint> Constraints(
        EntityModel entity,
        CreateTableStatement table,
        Dictionary<string, string> byColumn,
        NamingConvention convention
    )
    {
        var keyColumns = table.Columns.Where(x => x.PrimaryKey).Select(x => x.Name).ToList();

        if (keyColumns.Count > 0)
        {
            yield return new ComparedConstraint(
                ConstraintRole.PrimaryKey,
                Members(keyColumns, byColumn),
                string.Empty,
                Derived(ConstraintKind.Primary),
                ConstraintNames.OfColumnKey(table.Table.Name),
                entity
                    .Constrained()
                    .FirstOrDefault(x => x.Constraint.Kind == ConstraintKind.Primary)
                    .Constraint
            );
        }

        foreach (var definition in table.TableConstraints ?? [])
        {
            yield return ShapeOf(entity, definition, byColumn, convention);
        }
    }

    private static ComparedConstraint ShapeOf(
        EntityModel entity,
        ConstraintDef definition,
        Dictionary<string, string> byColumn,
        NamingConvention convention
    )
    {
        var role = definition.Kind switch
        {
            ConstraintIrKind.PrimaryKey => ConstraintRole.PrimaryKey,
            ConstraintIrKind.Unique => ConstraintRole.Unique,
            ConstraintIrKind.Regex => ConstraintRole.Regex,
            _ => ConstraintRole.Check,
        };

        var (constraint, owner) = entity
            .Constrained()
            .FirstOrDefault(x =>
                entity.NameOf(x.Constraint, x.Owner, convention) == definition.Name
                && MayBe(x.Constraint.Kind, role)
            );

        var derived = constraint is null
            ? null
            : entity.NameOf(constraint with { SqlName = null }, owner, convention);

        return new ComparedConstraint(
            role,
            definition.Columns.Count > 0 || constraint is null
                ? Members(definition.Columns, byColumn)
                : NamedBy(constraint, byColumn.Values),
            ConditionOf(definition, byColumn),
            derived == definition.Name ? Derived(constraint!.Kind) : definition.Name,
            definition.Name,
            constraint
        );
    }

    // A 'unique' over the column of the key gives the key its name.
    private static bool MayBe(ConstraintKind kind, ConstraintRole role) =>
        role switch
        {
            ConstraintRole.PrimaryKey => kind is ConstraintKind.Primary or ConstraintKind.Unique,
            ConstraintRole.Unique => kind == ConstraintKind.Unique,
            ConstraintRole.Regex => kind == ConstraintKind.Regex,
            _ => kind is not (ConstraintKind.Primary or ConstraintKind.Unique),
        };

    // The table gives a check of the entity no columns: they are the members that its expression names.
    private static EquatableArray<string> NamedBy(
        ConstraintModel constraint,
        IEnumerable<string> members
    ) =>
        new([
            // Sorted, since the order of the columns says nothing.
            .. members
                .Where(x => MemberDeclarations.Names(constraint, x))
                .Order(System.StringComparer.Ordinal),
        ]);

    private static string Derived(ConstraintKind kind) => $"(derived {kind})";

    private static EquatableArray<string> Members(
        IReadOnlyList<string> columns,
        Dictionary<string, string> byColumn
    ) => new([.. columns.Select(x => byColumn[x])]);

    private static string ConditionOf(
        ConstraintDef definition,
        Dictionary<string, string> byColumn
    ) =>
        definition.Condition is null
            ? string.Empty
            : Relabelled(PostgreSqlRenderer.Instance.CheckCondition(definition), byColumn)
                + "\n"
                + Relabelled(SqliteRenderer.Instance.CheckCondition(definition), byColumn);

    // The condition with the member of each quoted column in its place. What stands in a text literal is left.
    private static string Relabelled(string sql, Dictionary<string, string> byColumn)
    {
        var relabelled = new StringBuilder(sql.Length);
        var at = 0;

        while (at < sql.Length)
        {
            var quote = sql[at];

            if (quote is not ('"' or '\''))
            {
                relabelled.Append(quote);
                at++;

                continue;
            }

            var close = sql.IndexOf(quote, at + 1);
            var end = close < 0 ? sql.Length : close;
            var content = sql.Substring(at + 1, end - at - 1);

            var member =
                quote == '"' && byColumn.TryGetValue(content, out var name) ? name : content;

            relabelled.Append(quote).Append(member).Append(quote);
            at = end + 1;
        }

        return relabelled.ToString();
    }
}
