using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a command writes and filters by, with the values it binds.</summary>
/// <param name="Assignments">What it assigns.</param>
/// <param name="OnConflict">What its <c>on conflict … update</c> assigns.</param>
/// <param name="Where">The conditions it filters by.</param>
/// <param name="Binds">The values it binds.</param>
/// <param name="Positions">The positions that an insert computes, which its assignments do not give.</param>
/// <param name="Omitted">What an insert leaves out; nothing for another command.</param>
internal sealed record TranslatedCommand(
    IReadOnlyList<SqlAssignment> Assignments,
    IReadOnlyList<SqlAssignment> OnConflict,
    IReadOnlyList<SqlExpr> Where,
    IReadOnlyList<SqlBind> Binds,
    IReadOnlyList<SqlAssignment> Positions,
    InsertOmissions Omitted
);

/// <summary>Builds the statement of a command that passed its rules.</summary>
internal static class CommandStatements
{
    // The statement of one command under a result shape, which an insert always has: the planner infers it where none
    // is written. An update or a delete without one counts the rows affected and has no RETURNING.
    public static SqlStatement Of(
        CommandModel cmd,
        CatalogEntity root,
        NamingConvention convention,
        ReturningShape? shape,
        TranslatedCommand translated
    )
    {
        var entity = root.Model;
        var table = EntityTables.Of(entity, root.DefaultSchema, convention);

        if (cmd.Kind == CommandKind.Insert)
        {
            var written = translated
                .Assignments.Concat(SchemaFill.OfInsert(translated.Omitted, convention))
                .Concat(translated.Positions)
                .ToList();

            return new InsertStatement(
                table,
                written.Select(x => x.Column).ToList(),
                written.Select(x => x.Value).ToList(),
                ReturningColumns(
                    shape
                        ?? throw new System.InvalidOperationException(
                            "An insert returns a row, so its plan has a shape."
                        ),
                    entity,
                    convention
                ),
                Resolution(cmd, entity, convention, translated)
            )
            {
                OverridesGeneratedKey = cmd.Assignments.Any(x =>
                    x.Overwrite is not null
                    && entity.Properties.Any(p => p.Name == x.Column && p.IsGenerated)
                ),
            };
        }

        // A subquery in the condition is correlated with the row through its alias.
        var rowAlias = translated.Where.Any(x => x is ExistsExpr) ? cmd.Alias : null;
        var returning = shape is null ? null : ReturningColumns(shape, entity, convention);

        return cmd.Kind == CommandKind.Update
            ? new UpdateStatement(
                table,
                [
                    .. translated.Assignments,
                    .. SchemaFill.OfUpdate(entity, convention, rowAlias: null),
                ],
                translated.Where,
                returning,
                rowAlias
            )
            : new DeleteStatement(table, translated.Where, returning, rowAlias);
    }

    private static ConflictResolution? Resolution(
        CommandModel command,
        EntityModel entity,
        NamingConvention convention,
        TranslatedCommand translated
    )
    {
        if (command.Conflict is not { } conflict)
        {
            return null;
        }

        var key = conflict.Key.Select(x => KeyColumn(x, entity, convention)).ToList();

        var update = conflict.IsIgnore
            ? null
            : new ConflictUpdate(
                command.Alias,
                [
                    .. translated.OnConflict,
                    .. SchemaFill.OfUpdate(entity, convention, command.Alias),
                ]
            );

        return new ConflictResolution(key, update);
    }

    private static string KeyColumn(string name, EntityModel entity, NamingConvention convention) =>
        entity.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? EntityColumns.ValueColumn(property, convention)
            : EntityColumns.ForeignKeyColumn(
                EntityColumns.ToOne(entity).First(x => x.Name == name),
                convention
            );

    // The RETURNING column list (database names) for a result shape: Entity → all columns; Projection → the
    // projected members; Scalar → the single member.
    private static List<string> ReturningColumns(
        ReturningShape shape,
        EntityModel entity,
        NamingConvention convention
    ) =>
        shape.Kind == ReturningKind.Entity
            ? EntityColumns.SelectColumnNames(entity, convention)
            : shape
                .Members.Select(m =>
                {
                    var prop = entity.Properties.First(x => x.Name == m.Name);
                    return EntityColumns.ValueColumn(prop, convention);
                })
                .ToList();
}
