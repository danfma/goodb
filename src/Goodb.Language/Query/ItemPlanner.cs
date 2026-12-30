using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Reads one item of a <c>Map</c> whose elements are entities (047): the element whose owner is the row and whose key is
/// the one written. It is a row of its own, left joined, which may not be there; under a <c>when</c>, whose values are
/// not bound for every run of the statement, it is read by a query of one row instead.
/// </summary>
internal sealed class ItemPlanner(
    UnitScope scope,
    PlanningContext context,
    CollectionPlanner collections
)
{
    /// <summary>The name of the row of an item, which no name of a unit is.</summary>
    public const string RowName = "$item";

    /// <summary>
    /// What <paramref name="read"/> gives for the row of the item, or null after reporting why there is none.
    /// </summary>
    public Operand? Read(ItemExpression item, System.Func<RowSymbol, Operand?> read)
    {
        if (Find(item) is not { } found)
        {
            return null;
        }

        if (scope.Guards.Count == 0)
        {
            if (!scope.TryAddJoin(found.Join, scope.JoinTargetDepth(found.Join), item.Location))
            {
                return null;
            }

            return Among(found.Row, read);
        }

        // Under 'when', the item is read through a private scalar SelectBlock, so enter a nested block for its joins.
        var joins = new List<SqlJoin>();
        var outer = scope.EnterNestedBlock(joins);

        try
        {
            scope.Declare(found.Row);

            var operand = read(found.Row);

            return operand is null
                ? null
                : operand with
                {
                    Sql = OneRow(found.Join, operand, joins),
                };
        }
        finally
        {
            scope.Leave(outer);
        }
    }

    /// <summary>The row of the item, joined here, or null after reporting why there is none.</summary>
    public RowSymbol? Row(ItemExpression item)
    {
        if (Find(item) is not { } found)
        {
            return null;
        }

        if (!scope.TryAddJoin(found.Join, scope.JoinTargetDepth(found.Join), item.Location))
        {
            return null;
        }

        return found.Row;
    }

    private static ScalarExpr OneRow(SqlJoin item, Operand value, List<SqlJoin> joins) =>
        new(
            new SelectBlock(item.Target, [new ExpressionItem(value.Sql)])
            {
                Joins = [.. joins],
                Where = [item.On],
            }
        );

    private Operand? Among(RowSymbol row, System.Func<RowSymbol, Operand?> read)
    {
        var outer = scope.Enter();

        try
        {
            scope.Declare(row);

            return read(row);
        }
        finally
        {
            scope.Leave(outer);
        }
    }

    // One row for each item of the unit: the same key of the same map of the same row is the same join.
    private ItemRow? Find(ItemExpression item)
    {
        if (Owned(item) is not { } owned)
        {
            return null;
        }

        var member = owned.Entity.Model.Properties.First(x =>
            x.Name == owned.Reference.Key!.Member
        );

        var type = GoodbType.From(member.DslType);
        var translator = new PredicateTranslator(scope);

        // A key that may be missing is not sought (052), as 'ContainsKey' seeks none.
        if (translator.Sought(item.Key, type, member) is not { } key)
        {
            return null;
        }

        var table = EntityTables.Of(
            owned.Entity.Model,
            owned.Entity.DefaultSchema,
            context.Convention
        );

        // The alias of the owner is not enough: queries side by side give theirs the same one.
        var map = new MapRead(
            new TableSource(table, RowName),
            owned.Correlation(RowName),
            owned.Reference.Name
        );

        var found = scope.Items.FirstOrDefault(x => x.Map == map && x.Key == key.Sql);

        if (found is not null)
        {
            return found;
        }

        // The alias of an item is its own in the statement: its join is told apart from that of another key by it.
        var alias = context.Alias(
            owned.OwnerAlias + "." + owned.Reference.Name,
            scope.Aliases.Concat(scope.Items.Select(x => x.Join.Target.Alias!))
        );

        var column = new Operand(
            context.Entities.ColumnOf(owned.Entity, member, alias, context.Convention),
            type,
            member
        );

        if (translator.Matches(column, key, item.Key.Location) is not { } matches)
        {
            return null;
        }

        var on = new LogicalExpr(LogicalOperator.And, owned.Correlation(alias), matches);
        var row = new RowSymbol(RowName, alias, owned.Entity, IsOptional: true) { IsItem = true };

        return scope.Keep(
            new ItemRow(
                map,
                key.Sql,
                row,
                new SqlJoin(new TableSource(table, alias), JoinKind.Left, on)
            )
        );
    }

    // The map that the item is of: a path of the row to it, itself or named by a 'let'.
    private OwnedCollection? Owned(ItemExpression item)
    {
        // Said before what is wrong with the collection itself, which no key would read.
        if (scope.ReferenceOf(item.Receiver) is { Kind: not ReferenceKind.Map } reference)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidItemRead,
                item.Location,
                ItemRefusals.NotOfAMap(reference.Kind)
            );

            return null;
        }

        return collections.Owned(item.Receiver);
    }
}

/// <summary>The row of an item and what joins it, under what names it.</summary>
/// <param name="Map">The map that the item is of.</param>
/// <param name="Key">The key sought.</param>
/// <param name="Row">The row of the item.</param>
/// <param name="Join">What joins it.</param>
internal sealed record ItemRow(MapRead Map, SqlExpr Key, RowSymbol Row, SqlJoin Join);

/// <summary>A map of a row as the statement reads it, whatever the alias of an element of it.</summary>
/// <param name="Elements">The table of the elements, under a name that stands for any.</param>
/// <param name="Correlation">What ties an element under that name to the row.</param>
/// <param name="Member">The map, two of which may hold the same elements under other keys.</param>
internal sealed record MapRead(TableSource Elements, SqlExpr Correlation, string Member);
