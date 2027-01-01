using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Reads collections and queries in parentheses (026).</summary>
internal sealed class CollectionPlanner(UnitScope scope, PlanningContext context)
{
    /// <summary>How many queries were written so far, which tells whether a part of the statement reads one.</summary>
    public int Count { get; private set; }

    /// <summary>Reports what is wrong with a collection that nothing reads.</summary>
    public void Check(Expression collection)
    {
        if (Open(collection, rowName: null) is { } opened)
        {
            CheckSelected(opened);
            scope.Leave(opened.Outer);
        }
    }

    /// <summary>
    /// Plans the rows of a collection and leaves its names in scope, for its select list to be translated;
    /// <see cref="UnitScope.Leave"/> ends it. Null after reporting why there are no rows.
    /// </summary>
    /// <param name="collection">The collection.</param>
    /// <param name="rowName">The name of a row, where the collection is a path, which declares none.</param>
    /// <param name="allowTableCollectionQuery">
    /// Whether a query may directly read a collection that has a table of its own (allowed inside aggregate functions).
    /// </param>
    public CollectionRows? Open(
        Expression collection,
        string? rowName,
        bool allowTableCollectionQuery = false
    )
    {
        var (written, named) = Definition(collection, scope.Let, among: null);
        var site = scope.Capture();
        var outerNames = named ?? site;

        if (
            written is SubqueryExpression { Query: var reading }
            && context.HeldQueries.TryGetValue(reading, out var held)
        )
        {
            return OpenHeld(reading, held, named ?? site, site);
        }

        if (written is SubqueryExpression { Query.LetsBefore.Count: > 0 } outside)
        {
            return OpenAfterLets(outside, named, allowTableCollectionQuery);
        }

        if (written is SubqueryExpression { Query.ReadsQueries: true } combined)
        {
            return OpenCombined(combined.Query, named, site);
        }

        if (
            ResolveSource(collection, written, named, allowTableCollectionQuery)
            is not var (query, owned, entity, isTableCollection)
        )
        {
            return null;
        }

        // Enter the nested block atomically after caller joins from Owned(segments) are already recorded in the
        // caller's Joins, _takenAliases, and _aliasDepths.
        var stages = new QueryStages();
        var outer = scope.EnterNestedBlock(stages.Current.FilterJoins);

        if (named is { } names)
        {
            scope.Use(names);
        }

        var name = query?.Alias ?? rowName ?? "__element";
        var alias = context.Alias(name, scope.Aliases);
        var isWritten = name[0] != ReadValuesQuery.Hidden;

        var isValueTableItem =
            query is not null
            && isTableCollection
            && entity.Model is { CollectionOwner: not null, Record: null };

        if (isValueTableItem)
        {
            scope.DeclareAlias(alias);

            scope.Declare(
                name,
                ValueOfItem(entity, alias) with
                {
                    Declaration = isWritten ? query?.Location : null,
                }
            );
        }
        else
        {
            scope.Declare(
                new RowSymbol(name, alias, entity)
                {
                    Declaration = isWritten ? query?.Location : null,
                }
            );
        }

        scope.Loop = LoopOf(stages, alias, entity);

        if (owned is not null)
        {
            stages.Current.Where.Add(owned.Correlation(alias));

            // The elements of a List come in its order (030), which the keys of the query go before.
            stages.SourceOrder = new ListOrder(
                entity,
                alias,
                context.Convention,
                context.Entities
            ).OwnOrder(owned.Reference);
        }

        if (query is not null)
        {
            var row = isValueTableItem ? null : new RowSymbol(name, alias, entity);
            ReadClauses(query, stages, row, outerNames, alias, entity);
        }

        // Leave scope.Joins bound to the nested block's active FilterJoins until scope.Leave(outer) restores the caller.
        scope.Joins = stages.Current.FilterJoins;
        Count++;

        var table = new TableSource(
            EntityTables.Of(entity.Model, entity.DefaultSchema, context.Convention),
            alias
        );

        return new CollectionRows(outer, site, query, stages, table, entity, name, alias);
    }

    // The 'let's are read where the query stands, outside of its loop (107), and the query is one that names them.
    private CollectionRows? OpenAfterLets(
        SubqueryExpression written,
        VisibleNames? named,
        bool allowTableCollectionQuery
    )
    {
        var around = scope.Capture();
        var errorsBefore = context.Errors;
        scope.Use(named ?? around);

        new LetsBeforePlanner(scope, context, this).Declare(
            written.Query,
            context.UsesIn(written.Query)
        );

        var rows =
            context.Errors > errorsBefore
                ? null
                : Open(written.WithoutLetsBefore(), rowName: null, allowTableCollectionQuery);

        // What is around the rows is what was here before the 'let's.
        if (rows is null)
        {
            scope.Use(around);

            return null;
        }

        return rows with
        {
            Outer = rows.Outer.Among(around),
        };
    }

    /// <summary>Computes the value once for the statement (107), and reads it from there.</summary>
    public Operand HoldValue(string name, Operand value)
    {
        // What is only checked is in no statement.
        var rows = scope.IsReadApart ? "$" + name : context.ComputedAlias(name);

        if (!scope.IsReadApart)
        {
            context.Held.Add(HeldBlock.OfValue(rows, PredicateTranslator.Output(value)));
        }

        return value.AsColumn(rows, HeldValueExpr.Column) with
        {
            Sql = new HeldValueExpr(rows, StoredColumn.TypeOf(value.Sql, value.Type)),
        };
    }

    /// <summary>Computes the rows of a query once for the statement (107), and gives the query that reads them.</summary>
    public SubqueryExpression? HoldRows(string name, SubqueryExpression query, string calls) =>
        new HeldQueryPlanner(scope, context, this).Hold(name, query, calls);

    private CollectionRows OpenHeld(
        QueryBlockModel query,
        HeldRows held,
        VisibleNames names,
        VisibleNames site
    )
    {
        var alias = context.Alias(query.Alias, scope.Aliases);
        var stages = new QueryStages { SourceOrder = held.OrderOf(alias) };
        var outer = scope.EnterNestedBlock(stages.Current.FilterJoins);
        scope.Use(names);

        scope.Declare(new RowSymbol(query.Alias, alias, held.Row) { Declaration = query.Location });

        scope.Loop = LoopOf(stages, alias, held.Row);
        Count++;

        return new CollectionRows(
            outer,
            site,
            query,
            stages,
            held.Source(alias),
            held.Row,
            query.Alias,
            alias
        );
    }

    private RowLoop LoopOf(QueryStages stages, string alias, CatalogEntity source) =>
        new(stages, alias, source, context)
        {
            Values = new ComputedValues(scope, context, stages, alias, source),
        };

    // The rows of several queries (098), which are planned among the names around them: they read none of this query.
    private CollectionRows? OpenCombined(
        QueryBlockModel written,
        VisibleNames? named,
        VisibleNames site
    )
    {
        var alias = context.Alias(written.Alias, scope.Aliases);
        var lexical = scope.Enter();

        if (named is { } among)
        {
            scope.Use(among);
        }

        var combined = new CombinedRowsPlanner(scope, context, this).Plan(
            written.SourceQueries,
            written.Alias,
            alias
        );

        scope.Leave(lexical);

        if (combined is null)
        {
            return null;
        }

        var query = CombinedRow.WithItsMembers(written, combined.Row.Model);
        var stages = new QueryStages();
        var outer = scope.EnterNestedBlock(stages.Current.FilterJoins);

        if (named is { } names)
        {
            scope.Use(names);
        }

        var row = new RowSymbol(query.Alias, alias, combined.Row) { Declaration = query.Location };
        scope.Declare(row);
        scope.Loop = LoopOf(stages, alias, combined.Row);
        ReadClauses(query, stages, row, named ?? site, alias, combined.Row);
        scope.Joins = stages.Current.FilterJoins;
        Count++;

        return new CollectionRows(
            outer,
            site,
            query,
            stages,
            combined.Source,
            combined.Row,
            query.Alias,
            alias
        );
    }

    private void ReadClauses(
        QueryBlockModel query,
        QueryStages stages,
        RowSymbol? row,
        VisibleNames outerNames,
        string alias,
        CatalogEntity source
    )
    {
        var uses = context.UsesIn(query);

        new ClausePlanner(scope, context, stages, uses)
        {
            Row = row,
            OuterNames = outerNames,
            RootAlias = alias,
            Source = source,
        }.Read(query.Clauses);
    }

    // Resolves the collection source and any caller-block owner navigation joins before entering the nested block.
    private (
        QueryBlockModel? Query,
        OwnedCollection? Owned,
        CatalogEntity Entity,
        bool IsTableCollection
    )? ResolveSource(
        Expression collection,
        Expression written,
        VisibleNames? named,
        bool allowTableCollectionQuery
    )
    {
        var lexical = scope.Enter();

        try
        {
            // A named collection is read with the names it was named among, whatever is declared where it is used.
            if (named is { } names)
            {
                scope.Use(names);
            }

            // A collection of values that an entity holds is read as the query of its values.
            var resolved =
                written is NameExpression path
                && scope.ReferenceOf(path) is { Storage: EntityMemberStorage values } read
                    ? ReadValuesQuery.Of(path, read, values.Member)
                    : written;

            var query = resolved is SubqueryExpression subquery ? subquery.Query : null;

            var segments = resolved switch
            {
                SubqueryExpression x => x.Query.SourceSegments,
                NameExpression x => x.Segments,
                _ => default,
            };

            if (query is { IsGroupSource: true })
            {
                scope.Report(
                    DiagnosticDescriptors.InvalidGroupScopeUse,
                    query.Location,
                    $"group '{segments[0].Text}' can only be queried inside an aggregate function, not as a collection"
                );

                return null;
            }

            var owned = segments.Count > 1 ? Owned(segments) : null;

            var entity =
                segments.Count > 1
                    ? owned?.Entity
                    : context.Entity(segments[0].Text, segments[0].Location);

            if (entity is null || IsQueryOfReadValues(query, owned))
            {
                return null;
            }

            var isTableCollection = owned?.Reference.Place == CollectionStorage.Table;

            if (query is not null && isTableCollection && !allowTableCollectionQuery)
            {
                Refuse(
                    collection,
                    $"'{segments[segments.Count - 1].Text}' has a table of its own, and is no source of a query; ask it with 'any(…)', 'all(…)', 'count(…)', 'in' or 'has_key(…)'"
                );

                return null;
            }

            return (query, owned, entity, isTableCollection);
        }
        finally
        {
            scope.Leave(lexical);
        }
    }

    // A collection of values has no rows of its own that a query in parentheses could read members of.
    private bool IsQueryOfReadValues(QueryBlockModel? query, OwnedCollection? owned)
    {
        if (
            owned?.Reference.Storage is null
            || query is null
            || query.Alias[0] == ReadValuesQuery.Hidden
        )
        {
            return false;
        }

        scope.Report(
            DiagnosticDescriptors.InvalidCollectionUse,
            query.Location,
            $"'{owned.Reference.Name}' is a collection of values; a query in parentheses is not read from it"
        );

        return true;
    }

    /// <summary>
    /// <c>Contains</c> and <c>ContainsKey</c> of a collection of values that an entity holds (047), which ask whether
    /// some element has the value, or the key.
    /// </summary>
    public Operand? Search(CallExpression call)
    {
        var reference = scope.ReferenceOf(call.Receiver)!;
        var isMap = reference.Kind == ReferenceKind.Map;

        if (call.Method == "ContainsKey" != isMap)
        {
            return Refuse(
                call,
                isMap
                    ? "a Map is searched by its keys, with 'has_key(…)'"
                    : $"'has_key' asks a Map, not a {reference.Kind}"
            );
        }

        if (call.Arguments.Count != 1)
        {
            return Refuse(call, $"'{call.Method}' takes one argument");
        }

        // The keys are asked of a member of the element, which a map that cannot be read may not have.
        var rows =
            !isMap ? call.Receiver
            : Owned(call.Receiver) is null ? null
            : KeysOf(call.Receiver, reference);

        if (rows is null)
        {
            return null;
        }

        return AnyMatchingValue(rows, call.Arguments[0], call.Location);
    }

    // Whether an entity-backed collection of values (047) has an element equal to 'sought'.
    private Operand? AnyMatchingValue(
        Expression collection,
        Expression sought,
        LocationInfo location
    )
    {
        var errorsBefore = context.Errors;

        if (Open(collection, rowName: null) is not { } rows)
        {
            return null;
        }

        try
        {
            var value = new PredicateTranslator(scope).Read(rows.Query!.Select.Value!);
            var held = value is null ? null : value with { Sql = new GroupExpr(value.Sql) };
            var name = ReadValuesQuery.Hidden + "sought";

            scope.Use(rows.Site);
            scope.Declare(name, new LetSymbol(held, null, ReadsRow: true));
            scope.Joins = rows.Stages.Current.FilterJoins;

            var item = new NameExpression(
                new EquatableArray<NameSegment>([new NameSegment(name, location)]),
                location
            );

            var equality = new ComparisonExpression(
                item,
                ComparisonOperator.Equal,
                sought,
                sought.Location
            );

            if (new PredicateTranslator(scope).Condition(equality) is { } condition)
            {
                rows.Stages.Current.Where.Add(condition);
            }

            if (context.Errors > errorsBefore)
            {
                return null;
            }

            return HasRows(rows);
        }
        finally
        {
            scope.Leave(rows.Outer);
        }
    }

    // The keys of a map that is read from an entity, as a query of them.
    private SubqueryExpression? KeysOf(Expression collection, ReferenceModel map)
    {
        var (written, _) = Definition(collection, scope.Let, among: null);

        return written is NameExpression path
            ? ReadValuesQuery.Of(path, map, map.Key!.Member)
            : null;
    }

    // The path or query behind an expression, and for a 'let' of one the names it was named among.
    private (Expression Written, VisibleNames? Among) Definition(
        Expression expression,
        System.Func<string, LetSymbol?> let,
        VisibleNames? among
    )
    {
        var written = expression.Unwrapped;

        if (NamedCollection(written, let) is not { Among: { } names } named)
        {
            return (written, among);
        }

        var used = ((NameExpression)written).Segments[0];
        context.Names?.Add(used.Location, used.Text, NameKind.Let, named.Declaration);

        return Definition(named.Collection!, names.Let, names);
    }

    /// <summary>
    /// The query that selects members and that a <c>let</c> gave <paramref name="name"/> to, as the source that it is
    /// (098); null where the name is of anything else.
    /// </summary>
    public SubqueryExpression? SourceNamed(NameExpression name) =>
        Definition(name, scope.Let, among: null).Written
            is SubqueryExpression { Query.HasSelect: true } named
        && named.Query.Select.HasMembers
            ? named with
            {
                ReadBy = name,
            }
            : null;

    private static LetSymbol? NamedCollection(
        Expression written,
        System.Func<string, LetSymbol?> let
    ) =>
        written is NameExpression { Segments.Count: 1 } name
        && let(name.Segments[0].Text) is { Collection: not null } found
            ? found
            : null;

    /// <inheritdoc cref="ItemPlanner.Read"/>
    public Operand? Item(ItemExpression item, System.Func<RowSymbol, Operand?> read) =>
        new ItemPlanner(scope, context, this).Read(item, read);

    /// <inheritdoc cref="ItemPlanner.Row"/>
    public RowSymbol? ItemRow(ItemExpression item) =>
        new ItemPlanner(scope, context, this).Row(item);

    // The one value of a row of the table of a collection of values.
    internal LetSymbol ValueOfItem(CatalogEntity entity, string alias)
    {
        var property = entity.Model.Properties.First(x => x.Name == CollectionTables.Value);

        return new LetSymbol(
            new Operand(
                new ColumnExpr(
                    alias,
                    EntityColumns.ValueColumn(property, context.Convention),
                    property.Stored
                ),
                GoodbType.From(property.DslType)
            ),
            null,
            ReadsRow: true
        );
    }

    private ColumnExpr ColumnOf(CollectionRows rows, PropertyModel property) =>
        new(rows.Alias, EntityColumns.ValueColumn(property, context.Convention), property.Stored);

    /// <summary>
    /// Whether a collection with a table holds a value, or a <c>Map</c> a key: whether there is a row of it for this
    /// owner with that value or key.
    /// </summary>
    public Operand? Holds(CallExpression call, string member, ValueCollectionSearch search)
    {
        var column = member == CollectionTables.Key ? CollectionTables.Key : CollectionTables.Value;
        var errorsBefore = context.Errors;

        if (Open(call.Receiver, rowName: null) is not { } rows)
        {
            return null;
        }

        try
        {
            if (rows.Entity.Model.Record is { } item && column == CollectionTables.Value)
            {
                return HoldsItem(call, rows, item);
            }

            var property = rows.Entity.Model.Properties.First(x => x.Name == column);
            var type = GoodbType.From(property.DslType);

            // The value that is sought is read among the names around the call, not among those of the rows;
            // scope.Joins stays on rows.Stages.Current.FilterJoins so joins needed by sought stay inside EXISTS.
            var names = scope.Capture();
            scope.Use(rows.Site);
            scope.Joins = rows.Stages.Current.FilterJoins;
            var sought = search.Sought(call, type);
            scope.Use(names);

            if (sought is null || context.Errors > errorsBefore)
            {
                return null;
            }

            rows.Stages.Current.Where.Add(
                new ComparisonExpr(
                    ColumnOf(rows, property),
                    ComparisonOperator.Equal,
                    sought.Sql,
                    type
                )
            );

            return HasRows(rows);
        }
        finally
        {
            scope.Leave(rows.Outer);
        }
    }

    // Whether there is a row whose members are all those of the item that a parameter holds, NULL being equal to NULL.
    // It is the record that says which record the parameter is of, as in a write.
    private Operand? HoldsItem(CallExpression call, CollectionRows rows, string item)
    {
        if (
            call.Arguments.Count != 1
            || call.Arguments[0] is not ParameterExpression written
            || context.Query.DeclaredParameters.FirstOrDefault(x => x.Name == written.Name)
                is not { IsList: false, MayBeMissing: false } parameter
            || parameter.ClrType != $"global::{rows.Entity.Model.ItemRecord}"
        )
        {
            scope.Invalid(
                call.Location,
                $"'{call.Written}' looks for a parameter of type '{item}'"
            );

            return null;
        }

        if (rows.Entity.Model.Properties.Any(x => !GoodbType.From(x.DslType).IsComparable))
        {
            scope.Invalid(
                call.Location,
                $"'{call.Written}' compares every member of an item, and a 'JsonText' member is not compared"
            );

            return null;
        }

        foreach (var property in CollectionTables.ItemMembers(rows.Entity.Model))
        {
            var type = GoodbType.From(property.DslType);
            var column = ColumnOf(rows, property);

            var member = new ParameterInput(
                parameter.Name,
                ReadsValue: false,
                ConvertedValue.Of(property.CSharp, property.IsNullable),
                new ReferenceKeyPart(Naming.ToPascalCase(property.Name))
                {
                    CSharp = property.CSharp,
                }
            );

            var sought = new ParamExpr(scope.Add(member, type), type);
            var equal = new ComparisonExpr(column, ComparisonOperator.Equal, sought, type);

            rows.Stages.Current.Where.Add(
                property.IsNullable
                    ? new GroupExpr(
                        new LogicalExpr(
                            LogicalOperator.Or,
                            new LogicalExpr(
                                LogicalOperator.And,
                                new IsNullExpr(column, Negated: false),
                                new IsNullExpr(sought, Negated: false)
                            ),
                            equal
                        )
                    )
                    : equal
            );
        }

        return HasRows(rows);
    }

    private static Operand HasRows(CollectionRows rows)
    {
        var block = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection([new ExpressionItem(new OneExpr(GoodbType.Int))], [], [])
        );

        return new Operand(new ExistsBlockExpr(Unordered(block), Negated: false), GoodbType.Bool);
    }

    // A count and a test read nothing of what a query selects, which is checked all the same.
    internal void CheckSelected(CollectionRows rows)
    {
        if (rows.Query is not { HasSelect: true } query)
        {
            return;
        }

        var select = query.Select;

        var computed = ComputedSelection.Listed(
            query,
            rows.Entity,
            context.Entities.Functions.Written.RowMembers
        );

        foreach (var field in select.Projection)
        {
            if (
                rows.Entity.Model.Properties.All(x => x.Name != field.Name)
                && computed.All(x => x.Name != field.Name)
            )
            {
                context.Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    field.Location,
                    field.Name,
                    CombinedRow.NameOf(rows.Entity)
                );
            }
        }

        if (select.Shape is { } shape)
        {
            new ShapeValidator(
                context.Query.Name,
                context.Entities,
                context.Diagnostics,
                context.Names
            ).Validate(shape.Nodes, rows.Entity, recordType: null, into: null, isElement: true);
        }

        var values = ValuesOf(select, computed);

        RefuseUntypedNulls(query);
        scope.ReadApart(() => CheckValues(values));
    }

    private void CheckValues(IReadOnlyList<Expression> values)
    {
        var translator = new PredicateTranslator(scope);

        // An item of entities that is selected whole is no value to check; complete entity keys are valid projections (086).
        foreach (var value in values.Where(x => x is not NullExpression && !scope.IsWholeItem(x)))
        {
            if (scope.IsKey(value.Unwrapped))
            {
                translator.ReadCompleteKey(value);

                continue;
            }

            translator.Read(value);
        }
    }

    // The 'null' of a query that a 'let' names takes its type from the queries beside it (098). Where the name is a source,
    // those say whether there is one; where it is none, there are no such queries.
    private void RefuseUntypedNulls(QueryBlockModel query)
    {
        var untyped = (query.Select.Composition?.Members ?? new([]))
            .Where(x => x.Value is NullExpression)
            .ToList();

        if (untyped.Count == 0 || IsSourceByName(query))
        {
            return;
        }

        foreach (var member in untyped)
        {
            var isSaid = context.Diagnostics.Any(x =>
                x.Descriptor == DiagnosticDescriptors.UnmatchedQueryMembers
                && x.Location == member.Location
            );

            if (isSaid)
            {
                continue;
            }

            context.Report(
                DiagnosticDescriptors.UnmatchedQueryMembers,
                member.Location,
                $"'{member.Name}' is 'null', and no other query gives it a type"
            );
        }
    }

    private bool IsSourceByName(QueryBlockModel query) =>
        context.Query.Body.Expressions.Any(x =>
            x is SubqueryExpression { ReadBy: not null } source
            && source.Query.Location == query.Location
        );

    // The order of rows that are not paged says nothing to what asks about all of them.
    internal static SelectBlock Unordered(SelectBlock block) =>
        block.Take is null && block.Skip is null ? block with { OrderBy = [] } : block;

    private Operand? Refuse(Expression expression, string message)
    {
        scope.Report(DiagnosticDescriptors.InvalidCollectionUse, expression.Location, message);

        return null;
    }

    /// <summary>
    /// The collection of a row that an expression names, by its path or by a <c>let</c> of it, with the joins that lead
    /// to the row; or null after reporting why it names none.
    /// </summary>
    public OwnedCollection? Owned(Expression collection)
    {
        var (written, named) = Definition(collection, scope.Let, among: null);

        if (written is not NameExpression { Segments.Count: > 1 } path)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidItemRead,
                collection.Location,
                ItemRefusals.NotAMap
            );

            return null;
        }

        var outer = scope.Enter();

        try
        {
            if (named is { } names)
            {
                scope.Use(names);
            }

            return Owned(path.Segments);
        }
        finally
        {
            scope.Leave(outer);
        }
    }

    // The collection of a row, as 'c.orders': the elements that refer to the row the path leads to.
    private OwnedCollection? Owned(EquatableArray<NameSegment> segments)
    {
        var first = segments[0];

        if (scope.Row(first.Text) is not { } row)
        {
            scope.ReportUndeclared(first);

            return null;
        }

        scope.Say(first, row);

        if (!scope.CheckConditionalAccess(segments, row))
        {
            return null;
        }

        var owner = row.Entity;
        var alias = row.SqlAlias;
        var from = alias;
        var mayBeAbsent = row.IsOptional;

        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];

            var reference = owner.Model.References.FirstOrDefault(x => x.Name == segment.Text);

            if (reference is null || context.Entities.Target(owner, reference) is not { } target)
            {
                context.Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    segment.Location,
                    segment.Text,
                    owner.Model.Name
                );

                return null;
            }

            context.Names?.Add(
                segment.Location,
                segment.Text,
                reference.DeclaredAt is null ? NameKind.BuiltinMember : NameKind.Member,
                reference.DeclaredAt
            );

            var isLast = i == segments.Count - 1;

            if (isLast == (reference.Kind == ReferenceKind.Ref))
            {
                scope.Report(
                    DiagnosticDescriptors.InvalidCollectionUse,
                    segment.Location,
                    isLast
                        ? $"'{segment.Text}' is one row, not a collection"
                        : $"'{segment.Text}' is a collection; only the last part of a path is one"
                );

                return null;
            }

            if (isLast)
            {
                return Elements(reference, segment, owner, alias, target);
            }

            if (scope.Following(alias, reference.Name) is { } joined)
            {
                owner = target;
                alias = joined.SqlAlias;
                from = alias;
                mayBeAbsent = joined.IsOptional;

                continue;
            }

            mayBeAbsent |= !reference.IsRequired;
            var next = SourceAlias.Of(
                segment.Text,
                alias,
                isRoot: row.IsRoot && alias == row.SqlAlias
            );

            if (!reference.HasExplicitKey && !EntityColumns.HasIdentity(target.Model))
            {
                context.Report(
                    DiagnosticDescriptors.JoinWithoutSingleKey,
                    segment.Location,
                    segment.Text,
                    target.Model.Name
                );

                return null;
            }

            var join = ReferenceJoin.Create(
                context.Entities.ColumnsOf(owner, reference, context.Convention),
                alias,
                next,
                target.Model,
                target.DefaultSchema,
                mayBeAbsent,
                context.Convention
            );

            if (!scope.TryAddJoin(join, scope.JoinTargetDepth(from), segment.Location))
            {
                return null;
            }

            owner = target;
            alias = next;
        }

        return null;
    }

    /// <summary>
    /// The elements of the collection of a row, or null after reporting why they cannot be read.
    /// </summary>
    public OwnedCollection? Elements(
        ReferenceModel collection,
        NameSegment segment,
        CatalogEntity owner,
        string ownerAlias,
        CatalogEntity target
    )
    {
        // A refused List or Map is reported with the schema.
        if (
            !CollectionRules.CanBeRead(
                collection,
                target.Model,
                x => context.Entities.Target(target, x) is not null,
                x => context.Entities.ColumnsOf(target, x, context.Convention)
            )
        )
        {
            context.IsUnreadable = true;

            return null;
        }

        var backlinks = Backlinks.Of(target.Model, owner.Model, collection);

        if (backlinks.Count == 1)
        {
            if (!backlinks[0].HasExplicitKey && !EntityColumns.HasIdentity(owner.Model))
            {
                context.Report(
                    DiagnosticDescriptors.JoinWithoutSingleKey,
                    segment.Location,
                    segment.Text,
                    owner.Model.Name
                );

                return null;
            }

            return new OwnedCollection(
                target,
                collection,
                backlinks[0],
                ownerAlias,
                context.Entities.ColumnsOf(target, backlinks[0], context.Convention)
            );
        }

        if (backlinks.Count == 0 && !EntityColumns.HasIdentity(owner.Model))
        {
            if (collection.Owner is not null)
            {
                context.IsUnreadable = true;

                return null;
            }

            context.Report(
                DiagnosticDescriptors.JoinWithoutSingleKey,
                segment.Location,
                segment.Text,
                owner.Model.Name
            );

            return null;
        }

        // An 'owner:' that names nothing, or was not read, is reported with the schema.
        if (backlinks.Count == 0 ? collection.Owner is not null : collection.IsOptionRefused)
        {
            context.IsUnreadable = true;

            return null;
        }

        if (backlinks.Count == 0)
        {
            context.Report(
                DiagnosticDescriptors.CollectionWithoutBacklink,
                segment.Location,
                segment.Text,
                target.Model.Name,
                owner.Model.Name
            );
        }
        else
        {
            context.Report(
                DiagnosticDescriptors.AmbiguousCollectionBacklink,
                segment.Location,
                segment.Text,
                target.Model.Name,
                owner.Model.Name,
                string.Join(", ", backlinks.Select(x => x.Name)),
                backlinks[0].Name
            );
        }

        return null;
    }

    private static IReadOnlyList<Expression> ValuesOf(
        SelectModel select,
        IReadOnlyList<CompositionMember> computed
    ) =>
        select.Value is { } one
            ? [one]
            :
            [
                .. computed.Select(x => x.Value),
                .. select.Composition?.Members.Select(x => x.Value) ?? [],
            ];
}
