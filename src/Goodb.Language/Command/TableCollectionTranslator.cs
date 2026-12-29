using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Turns an assignment to a collection with a table (048) into the statements over that table: the whole collection from
/// a parameter, or <c>+=</c>, <c>-=</c> and <c>[key] =</c>.
/// </summary>
internal sealed class TableCollectionTranslator(
    CatalogEntity root,
    CommandModel command,
    EntityCatalog entities,
    NamingConvention convention,
    UnitScope scope
)
{
    /// <summary>The write of the assignment, or null after reporting why there is none.</summary>
    public CollectionWrite? Translate(ReferenceModel collection, Assignment assignment)
    {
        var table = TableOf(collection);

        var type = new ValueCollectionType(collection.Kind, table.Element, collection.KeyType);

        // What a value of the collection is, and the parameters that hold many, are judged as those of a column are.
        var operands = new CollectionAssignmentTranslator(
            scope,
            command.Alias,
            assignment,
            collection.Name,
            type
        );

        var statements = Statements(table, type, operands, assignment);

        return statements is null ? null : new CollectionWrite(collection.Name, statements);
    }

    private IReadOnlyList<CollectionStatement>? Statements(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        Assignment assignment
    )
    {
        if (command.Kind == CommandKind.Insert && !IsWhole(assignment))
        {
            return Refuse(
                assignment.Location,
                "an insert has no row to read, so it takes the whole collection, with '='"
            );
        }

        if (assignment.Key is { } key)
        {
            return Put(table, type, operands, assignment, key);
        }

        return assignment.Operator switch
        {
            AssignmentOperator.Replace => Replaced(table, type, operands, assignment),
            AssignmentOperator.Add => Added(table, type, operands, assignment),
            _ => Removed(table, type, operands, assignment),
        };
    }

    // A whole item or a whole collection: what is converted is each member of it, where it is bound.
    private static ParameterInput OfParameter(QueryParameter parameter) =>
        new(parameter.Name, ReadsValue: false, Converted: null, Part: null);

    private static bool IsWhole(Assignment assignment) =>
        assignment.Key is null && assignment.Operator == AssignmentOperator.Replace;

    private IReadOnlyList<CollectionStatement>? Replaced(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        Assignment assignment
    )
    {
        var value = assignment.Value;

        if (
            value.Kind != CommandValueKind.Parameter
            || operands.Declared(value.Text) is not { } parameter
        )
        {
            return Refuse(
                value.Location,
                $"'{assignment.Column}' takes a parameter of type '{type.Name}'; change its items with '+=' and '-='"
            );
        }

        if (!IsOfThisTable(table, operands, parameter))
        {
            operands.Mismatched(parameter);

            return null;
        }

        var source = OfParameter(parameter);
        var inserted = Insert(table, type, source, ItemConflictOf(type), appends: false);

        // Those that leave go first: one statement that deletes and inserts would meet the rows that are being deleted.
        return command.Kind == CommandKind.Insert
            ? [inserted]
            : [DeleteLeaving(table, type, source), inserted];
    }

    // A List is written by position, and a Map by key: the row that has it takes the new value. A Set has nothing to take.
    private static ItemConflict ItemConflictOf(ValueCollectionType type) =>
        type.IsSet ? ItemConflict.Skip : ItemConflict.Replace;

    private IReadOnlyList<CollectionStatement>? Added(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        Assignment assignment
    )
    {
        if (type.IsMap)
        {
            return Refuse(
                assignment.Location,
                $"'{assignment.Column}' is a Map; set an item with '{command.Alias}.{assignment.Column}[key] = value'"
            );
        }

        if (Operand(table, type, operands, assignment) is not { } source)
        {
            return null;
        }

        return
        [
            Insert(
                table,
                type,
                source,
                type.IsSet ? ItemConflict.Skip : ItemConflict.None,
                appends: true
            ),
        ];
    }

    private IReadOnlyList<CollectionStatement>? Removed(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        Assignment assignment
    )
    {
        if (type.IsMap)
        {
            if (operands.Single(assignment.Value, type.Key!) is not { } key)
            {
                return null;
            }

            return [Delete(table, table.Key!, key, ItemList.One, negated: false)];
        }

        if (Operand(table, type, operands, assignment) is not { } source)
        {
            return null;
        }

        if (table.IsOfRecord && table.Items.Any(x => !x.Stored.Value.IsComparable))
        {
            scope.Invalid(
                assignment.Location,
                $"'{assignment.Column}' has a 'JsonText' member, which is not compared, so no item is removed by its value"
            );

            return null;
        }

        if (table.IsOfRecord)
        {
            return [DeleteEqual(table, source)];
        }

        var list = source is ElementInput ? ItemList.One : ItemList.Values;
        var input = source is ElementInput single ? single.Value : source;

        return [Delete(table, table.Items[0], input, list, negated: false)];
    }

    // An item of a record is equal when all of its members are.
    private static CollectionStatement DeleteEqual(ItemTable table, SqlInput source) =>
        new(
            new DeleteItemsStatement(
                table.Table,
                new EquatableArray<string>([.. table.Owner.Select(x => x.Column)]),
                new EquatableArray<StoredType>([.. table.Owner.Select(x => x.Stored)]),
                new EquatableArray<string>([.. table.Items.Select(x => x.Column)]),
                new EquatableArray<StoredType>([.. table.Items.Select(x => x.Stored)])
            ),
            // A value to compare is not kept, and one of more digits than the column has is equal to none.
            [.. OwnerBinds(table), .. ValuesOf(table, source).Select(x => x with { Limit = null })]
        );

    private IReadOnlyList<CollectionStatement>? Put(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        Assignment assignment,
        CommandValue key
    )
    {
        if (!type.IsMap)
        {
            return Refuse(
                key.Location,
                $"'{assignment.Column}' is a {type.Name}; only a Map is written by key"
            );
        }

        if (assignment.HasChainedKeys)
        {
            return Refuse(
                key.Location,
                $"'{assignment.Column}' takes one key; chained keys are not supported on a Map"
            );
        }

        if (assignment.Operator != AssignmentOperator.Replace)
        {
            return Refuse(assignment.Location, "an item of a Map is set with '='");
        }

        var boundKey = operands.Single(key, type.Key!);

        var boundValue = table.IsOfRecord
            ? ItemParameter(table, type, operands, assignment.Value)
            : operands.Single(assignment.Value, type.Element);

        if (boundKey is null || boundValue is null)
        {
            return null;
        }

        return
        [
            InsertOf(
                table,
                [
                    new ItemsBind(boundKey, ItemList.One, GoodbType.From(type.Key!)),
                    .. ValuesOf(table, new ElementInput(boundValue)),
                ],
                ItemConflict.Replace,
                appends: false
            ),
        ];
    }

    // The one item of a record that a parameter holds, which no literal and no binding can be.
    private ParameterInput? ItemParameter(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        CommandValue value
    )
    {
        if (
            value.Kind == CommandValueKind.Parameter
            && operands.Declared(value.Text) is { } parameter
            && parameter.ClrType == table.Record
            && !parameter.IsList
            && !parameter.IsOptional
            && !parameter.MayBeMissing
        )
        {
            return OfParameter(parameter);
        }

        Refuse(
            value.Location,
            $"an item of this collection is a parameter of type '{type.Element}'"
        );

        return null;
    }

    // A record may be written with its module and be the same one, or have the same name and be another, so it is the
    // record that says which it is.
    private static bool IsOfThisTable(
        ItemTable table,
        CollectionAssignmentTranslator operands,
        QueryParameter parameter
    ) =>
        table.Record is not { } record
            ? operands.IsOfThisCollection(parameter)
            : parameter.Record is { } written
                && operands.IsOfThisCollection(
                    parameter with
                    {
                        DslType = parameter.DslType.Replace(written, table.Element),
                    }
                )
                && (
                    parameter.ClrType == record
                    || parameter.ClrType.EndsWith($"{record}>", System.StringComparison.Ordinal)
                );

    // What '+=' and '-=' take: a parameter of the collection's own kind, or one value.
    private SqlInput? Operand(
        ItemTable table,
        ValueCollectionType type,
        CollectionAssignmentTranslator operands,
        Assignment assignment
    )
    {
        var value = assignment.Value;

        if (
            value.Kind == CommandValueKind.Parameter
            && operands.Declared(value.Text) is { } parameter
            && (parameter.IsList || ValueCollectionType.Of(parameter.DslType) is not null)
        )
        {
            if (!IsOfThisTable(table, operands, parameter))
            {
                operands.Mismatched(parameter);

                return null;
            }

            return OfParameter(parameter);
        }

        var single = table.IsOfRecord
            ? ItemParameter(table, type, operands, value)
            : operands.Single(value, type.Element);

        return single is null ? null : new ElementInput(single);
    }

    private static CollectionStatement Insert(
        ItemTable table,
        ValueCollectionType type,
        SqlInput source,
        ItemConflict onConflict,
        bool appends
    )
    {
        List<ItemsBind> items =
            type.IsMap && source is not ElementInput
                ?
                [
                    new ItemsBind(source, ItemList.Keys, GoodbType.From(type.Key!)),
                    .. ValuesOf(table, source, ItemList.MapValues),
                ]
                : [.. ValuesOf(table, source)];

        return InsertOf(table, items, onConflict, appends);
    }

    // One list for each column of an item: of the one item that is given, or of each of many.
    private static IEnumerable<ItemsBind> ValuesOf(
        ItemTable table,
        SqlInput source,
        ItemList many = ItemList.Values
    ) =>
        table.Items.Select(x =>
        {
            var type = x.Stored.Value;

            if (source is not ElementInput single)
            {
                return new ItemsBind(source, many, type)
                {
                    Member = x.Property,
                    IsNullable = x.IsNullable,
                    CSharp = x.CSharp,
                    Limit = x.Limit,
                };
            }

            // The member of one item is bound as a part of its parameter.
            var value =
                x.Property is { } property && single.Value is ParameterInput parameter
                    ? parameter with
                    {
                        Converted = ConvertedValue.Of(x.CSharp, x.IsNullable),
                        Part = new ReferenceKeyPart(property) { CSharp = x.CSharp },
                    }
                    : single.Value;

            return new ItemsBind(value, ItemList.One, type)
            {
                IsNullable = x.IsNullable,
                Limit = x.Limit,
            };
        });

    private static CollectionStatement InsertOf(
        ItemTable table,
        IReadOnlyList<ItemsBind> items,
        ItemConflict onConflict,
        bool appends
    )
    {
        string[] columns =
        [
            .. table.Key is null ? [] : new[] { table.Key.Column },
            .. table.Items.Select(x => x.Column),
        ];

        var statement = new InsertItemsStatement(
            table.Table,
            new EquatableArray<string>([.. table.Owner.Select(x => x.Column)]),
            new EquatableArray<StoredType>([.. table.Owner.Select(x => x.Stored)]),
            new EquatableArray<string>(columns),
            new EquatableArray<StoredType>([
                .. table.Key is null ? [] : new[] { table.Key.Stored },
                .. table.Items.Select(x => x.Stored),
            ]),
            table.Position is { } position ? new ItemPosition(position.Column, appends) : null,
            new EquatableArray<string>([
                .. table.Owner.Select(x => x.Column),
                (table.Key ?? table.Position ?? table.Items[0]).Column,
            ]),
            onConflict
        );

        return new CollectionStatement(statement, [.. OwnerBinds(table), .. items]);
    }

    // The rows that the new collection does not have: by key, by value, or by a position past its end.
    private static CollectionStatement DeleteLeaving(
        ItemTable table,
        ValueCollectionType type,
        ParameterInput source
    )
    {
        if (table.Position is { } position)
        {
            var from = table.Owner.Count + 1;

            var beyond = new ComparisonExpr(
                new ColumnExpr(null, position.Column, position.Stored),
                ComparisonOperator.GreaterOrEqual,
                new ParamExpr(from, GoodbType.Int),
                GoodbType.Int
            );

            return new CollectionStatement(
                new DeleteStatement(table.Table, [.. OfOwner(table), beyond]),
                [.. OwnerBinds(table), new CountBind(source)]
            );
        }

        return type.IsMap
            ? Delete(table, table.Key!, source, ItemList.Keys, negated: true)
            : Delete(table, table.Items[0], source, ItemList.Values, negated: true);
    }

    private static CollectionStatement Delete(
        ItemTable table,
        ItemColumn column,
        SqlInput source,
        ItemList list,
        bool negated
    )
    {
        var type = column.Stored.Value;

        var condition = new InListExpr(
            new ColumnExpr(null, column.Column, column.Stored),
            new ParamExpr(table.Owner.Count + 1, type),
            negated,
            type
        );

        return new CollectionStatement(
            new DeleteStatement(table.Table, [.. OfOwner(table), condition]),
            [.. OwnerBinds(table), new ItemsBind(source, list, type)]
        );
    }

    private static IEnumerable<CollectionBind> OwnerBinds(ItemTable table) =>
        table.Owner.Select((_, i) => (CollectionBind)new OwnerKeyBind(i));

    private static IEnumerable<SqlExpr> OfOwner(ItemTable table) =>
        table.Owner.Select(
            (x, i) =>
            {
                var type = GoodbType.From(x.DslType);

                return (SqlExpr)
                    new ComparisonExpr(
                        new ColumnExpr(null, x.Column, x.Stored),
                        ComparisonOperator.Equal,
                        new ParamExpr(i + 1, type),
                        type
                    );
            }
        );

    private ItemTable TableOf(ReferenceModel collection)
    {
        var target = entities.Target(root, collection)!;
        var model = target.Model;
        var owner = entities.ColumnsOf(target, model.References[0], convention);

        ItemColumn? Column(string member) =>
            model.Properties.FirstOrDefault(x => x.Name == member) is { } property
                ? ColumnOf(model, property, property: null)
                : null;

        IReadOnlyList<ItemColumn> items = model.Record is null
            ? [Column(CollectionTables.Value)!]
            :
            [
                .. CollectionTables
                    .ItemMembers(model)
                    .Select(x => ColumnOf(model, x, Naming.ToPascalCase(x.Name))),
            ];

        return new ItemTable(
            EntityTables.Of(model, target.DefaultSchema, convention),
            owner,
            Column(CollectionTables.Key) is { } key && collection.Kind == ReferenceKind.Map
                ? key
                : null,
            collection.Kind == ReferenceKind.List ? Column(CollectionTables.Position) : null,
            items,
            model.Record ?? items[0].Stored.Value.Name
        )
        {
            // As a parameter of the record is typed.
            Record = model.ItemRecord is { } held ? $"global::{held}" : null,
        };
    }

    private ItemColumn ColumnOf(EntityModel items, PropertyModel member, string? property) =>
        new(
            EntityColumns.ValueColumn(member, convention),
            member.Stored,
            property,
            member.IsNullable,
            member.CSharp
        )
        {
            Limit = DecimalLimit.Of($"{items.Name}.{member.Name}", member.Stored, member.Size),
        };

    private IReadOnlyList<CollectionStatement>? Refuse(
        Diagnostics.LocationInfo location,
        string message
    )
    {
        scope.Invalid(location, message);

        return null;
    }

    private sealed record ItemColumn(
        string Column,
        StoredType Stored,
        string? Property,
        bool IsNullable,
        CSharpType? CSharp
    )
    {
        /// <summary>The digits after the point that the column holds (079).</summary>
        public DecimalLimit? Limit { get; init; }
    }

    private sealed record ItemTable(
        TableRef Table,
        IReadOnlyList<ReferenceColumn> Owner,
        ItemColumn? Key,
        ItemColumn? Position,
        IReadOnlyList<ItemColumn> Items,
        string Element
    )
    {
        public string? Record { get; init; }

        public bool IsOfRecord => Record is not null;
    }
}
