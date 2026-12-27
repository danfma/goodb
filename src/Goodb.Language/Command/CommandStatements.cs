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
/// <param name="Checks">The shared parts that C# compares, before the statement that writes them.</param>
/// <param name="FromSession">What an insert writes from the session for the members that it leaves out.</param>
/// <param name="ConflictKey">The columns of the key of its <c>on conflict</c>; empty without one.</param>
internal sealed record TranslatedCommand(
    IReadOnlyList<SqlAssignment> Assignments,
    IReadOnlyList<SqlAssignment> OnConflict,
    IReadOnlyList<SqlExpr> Where,
    IReadOnlyList<SqlBind> Binds,
    IReadOnlyList<SqlAssignment> Positions,
    InsertOmissions Omitted,
    IReadOnlyList<SharedPartCheck> Checks,
    IReadOnlyList<SqlAssignment> FromSession,
    IReadOnlyList<string> ConflictKey
);

/// <summary>Builds the statement of a command that passed its rules.</summary>
internal static class CommandStatements
{
    // The statement of one command under a result shape, which an insert always has: the planner infers it where none
    // is written. An update or a delete without one counts the rows affected and has no RETURNING.
    public static SqlStatement Of(
        CommandModel cmd,
        CatalogEntity root,
        EntityCatalog entities,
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
                .Concat(translated.FromSession)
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
                    root,
                    entities,
                    convention
                ),
                Resolution(cmd, root, convention, translated)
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
        var returning = shape is null ? null : ReturningColumns(shape, root, entities, convention);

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
        CatalogEntity root,
        NamingConvention convention,
        TranslatedCommand translated
    )
    {
        var entity = root.Model;

        if (command.Conflict is not { } conflict)
        {
            return null;
        }

        var update = conflict.IsIgnore
            ? null
            : new ConflictUpdate(
                command.Alias,
                [
                    .. translated.OnConflict,
                    .. SchemaFill.OfUpdate(entity, convention, command.Alias),
                ]
            );

        return new ConflictResolution(translated.ConflictKey, update);
    }

    /// <summary>The columns of the key of an <c>on conflict</c>.</summary>
    public static IReadOnlyList<string> ConflictKey(
        ConflictClause conflict,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        // A column that references share is one, however many of the names bring it.
        [.. conflict.Key.SelectMany(x => ColumnsOf(x, root, entities, convention)).Distinct()];

    private static IEnumerable<string> ColumnsOf(
        string name,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        root.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? [EntityColumns.ValueColumn(property, convention)]
            : entities
                .ColumnsOf(
                    root,
                    EntityColumns.ToOne(root.Model).First(x => x.Name == name),
                    convention
                )
                .Select(x => x.Column);

    // The RETURNING column list (database names) for a result shape: Entity → all columns; Projection → the
    // projected members; Scalar → the single member; Key → the columns of the key.
    private static List<ColumnExpr> ReturningColumns(
        ReturningShape shape,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        shape.Kind switch
        {
            ReturningKind.Entity => EntityColumns.InSelectOrder(
                root.Model,
                x => entities.ColumnsOf(root, x, convention),
                property => Returned(property, convention),
                (_, column) => new ColumnExpr(Alias: null, column.Column, column.Stored)
            ),
            ReturningKind.Key =>
            [
                .. entities
                    .KeyOf(root, convention)
                    .Columns.Select(x => new ColumnExpr(Alias: null, x.Column, x.Stored)),
            ],
            _ => shape
                .Members.Select(m =>
                    Returned(root.Model.Properties.First(x => x.Name == m.Name), convention)
                )
                .ToList(),
        };

    private static ColumnExpr Returned(PropertyModel property, NamingConvention convention) =>
        new(Alias: null, EntityColumns.ValueColumn(property, convention), property.Stored);
}
