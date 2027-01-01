using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Schema;

/// <summary>An entity as the table it is: its columns, constraints and foreign keys.</summary>
internal static class TableLowering
{
    /// <summary>
    /// Builds the neutral <see cref="CreateTableStatement"/> IR for an entity (Feature 014): value
    /// columns in declaration order, then a <c>&lt;ref&gt;_id</c> FK column per single reference, plus the
    /// table-level constraints and the foreign keys. Shared by the binding's CreateTable DDL and the schema-snapshot emitter so
    /// a migration-rendered table is identical to a from-scratch one (SC-002, parity by construction).
    /// </summary>
    public static CreateTableStatement BuildCreateTable(
        EntityModel declared,
        string schema,
        NamingConvention convention,
        ReferenceTargets targets,
        IReadOnlyList<SessionValueModel> sessions,
        DeclaredFunctions functions
    )
    {
        var entity = declared.WithKeptColumns();

        var tableRef = EntityTables.Of(entity, schema, convention);
        var members = EntityColumns.ConstraintMembers(entity, targets, convention);

        var ddlColumns = entity
            .Properties.Select(p =>
                ValueColumn(p, convention, sessions, functions) with
                {
                    Kept = KeptExpressionOf(p, entity, members, functions, convention),
                }
            )
            .ToList();

        var references = EntityColumns
            .ToOne(entity)
            .Select(x => (Reference: x, Columns: targets.ColumnsOf(entity, x, convention)))
            .ToList();

        foreach (var (reference, held) in references)
        {
            // A shared column is declared by the member that holds it.
            ddlColumns.AddRange(
                held.Own()
                    .Select(x => new ColumnDef(
                        x.Column,
                        GoodbType.From(x.DslType),
                        reference.IsRequired,
                        false,
                        Member: reference.Name
                    )
                    {
                        ColumnType = x.ColumnType,
                    })
            );
        }

        var foreignKeys = ForeignKeys.Of(entity, targets, schema, convention);

        var table = new CreateTableStatement(
            tableRef,
            ddlColumns,
            BuildTableConstraints(
                entity,
                members,
                references.ToDictionary(x => x.Reference.Name, x => x.Columns),
                convention
            ),
            foreignKeys
        )
        {
            // The one foreign key of the table of a collection is the one to its owner.
            Policies =
                entity.OwnerPolicies.Count > 0
                    ? PolicyDefinition.OfItems(entity, tableRef, foreignKeys.Single())
                    : PolicyDefinition.Of(entity, tableRef.Name, members, convention, sessions),
            Indexes = IndexDefinitions.Of(
                entity,
                tableRef.Name,
                members,
                references.ToDictionary(x => x.Reference.Name, x => x.Columns),
                convention,
                functions
            ),
        };

        return TableConstraints.Declare(table);
    }

    // The table-level constraints of the members and of the entity (012). `primary` and `concurrency` stay on the
    // column, handled above. What a check holds is a CheckCondition, whose text each renderer writes.
    private static List<ConstraintDef>? BuildTableConstraints(
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<ReferenceColumn>> references,
        NamingConvention convention
    )
    {
        var result = new List<ConstraintDef>();
        var table = EntityTables.NameOf(entity, convention);

        var colByMember = EntityColumns.ColumnsByMember(
            entity,
            x => references[x.Name],
            convention
        );

        // An optional reference of several columns is all there or not there at all: a foreign key says nothing of a
        // row that holds a part of the key alone.
        foreach (var reference in EntityColumns.ToOne(entity))
        {
            var own = references[reference.Name].Own();

            if (!reference.IsRequired && own.Count > 1)
            {
                result.Add(
                    AllOrNone(table, [.. own.Select(x => x.Column)], members, reference.Name)
                );
            }
        }

        foreach (var property in entity.Properties)
        {
            if (property.Size is { } size)
            {
                result.Add(SizeCheck(property, size, table, convention));
            }

            if (property.Constraints.Count == 0)
            {
                continue;
            }

            var col = EntityColumns.ValueColumn(property, convention);

            var column = new ColumnExpr(null, col, property.Stored);

            foreach (var c in property.Constraints)
            {
                switch (c.Kind)
                {
                    // A key without a name of its own is declared by its column.
                    case ConstraintKind.Primary when c.SqlName is { } keyName:
                        result.Add(
                            new ConstraintDef(ConstraintIrKind.PrimaryKey, [col], null, keyName)
                            {
                                IsNameWritten = true,
                            }
                        );

                        break;
                    case ConstraintKind.Unique:
                        result.Add(
                            new ConstraintDef(
                                ConstraintIrKind.Unique,
                                [col],
                                null,
                                c.SqlName ?? ConstraintNames.OfMember(c.Kind, table, col)
                            )
                            {
                                IsNameWritten = c.SqlName is not null,
                            }
                        );

                        break;
                    case ConstraintKind.Max:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.LessOrEqual, Arg(c, 0))),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.Min:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.GreaterOrEqual, Arg(c, 0))),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.MaxExclusive:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.Less, Arg(c, 0))),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.MinExclusive:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.Greater, Arg(c, 0))),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.MaxLength:
                        AddCheck(
                            result,
                            c,
                            Lengths(column, (ComparisonOperator.LessOrEqual, Arg(c, 0))),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.MinLength:
                        AddCheck(
                            result,
                            c,
                            Lengths(column, (ComparisonOperator.GreaterOrEqual, Arg(c, 0))),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.Length:
                        AddCheck(result, c, LengthOf(column, c), table, col);

                        break;
                    case ConstraintKind.Range:
                        AddCheck(
                            result,
                            c,
                            Bounds(
                                column,
                                (ComparisonOperator.GreaterOrEqual, Arg(c, 0)),
                                (ComparisonOperator.LessOrEqual, Arg(c, 1))
                            ),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.OneOf:
                        AddCheck(
                            result,
                            c,
                            new OneOfCondition(
                                column,
                                new EquatableArray<ConstraintArg>([.. c.Args])
                            ),
                            table,
                            col
                        );

                        break;
                    case ConstraintKind.Regex:
                        result.Add(
                            new ConstraintDef(
                                ConstraintIrKind.Regex,
                                [col],
                                new PatternCondition(
                                    c.Args.Count > 0 ? c.Args[0].Value : string.Empty
                                )
                                {
                                    ColumnType = property.ColumnType,
                                },
                                c.SqlName ?? ConstraintNames.OfMember(c.Kind, table, col)
                            )
                            {
                                IsNameWritten = c.SqlName is not null,
                            }
                        );

                        break;
                    case ConstraintKind.Check:
                        AddCheck(
                            result,
                            c,
                            CheckDefinition.Of(c, entity.Name, members, convention),
                            table,
                            col
                        );

                        break;
                }
            }
        }

        // Entity-level constraints (Feature 012 US2): composite UNIQUE / PRIMARY KEY over the
        // members they name, plus a cross-field `@check` expression.
        if (entity.Constraints.Count > 0)
        {
            foreach (var ec in entity.Constraints)
            {
                if (ec.Kind == ConstraintKind.Check)
                {
                    result.Add(
                        Check(
                            ec,
                            CheckDefinition.Of(ec, entity.Name, members, convention),
                            [],
                            ConstraintNames.OfEntity(ec.Kind, table, [])
                        )
                    );

                    continue;
                }

                // A column that a reference shares is one, however many of the members name it.
                var cols = ec
                    .Targets.SelectMany(x =>
                        colByMember.TryGetValue(x, out var columns)
                            ? columns
                            : throw new System.InvalidOperationException(
                                $"A constraint of '{entity.Name}' names '{x}', which is no member with a column."
                            )
                    )
                    .Distinct()
                    .ToList();

                if (cols.Count == 0)
                {
                    throw new System.InvalidOperationException(
                        $"A constraint of '{entity.Name}' names no member."
                    );
                }

                if (ec.Kind == ConstraintKind.Unique)
                {
                    result.Add(
                        new ConstraintDef(
                            ConstraintIrKind.Unique,
                            cols,
                            null,
                            ec.SqlName ?? ConstraintNames.OfEntity(ec.Kind, table, cols)
                        )
                        {
                            IsNameWritten = ec.SqlName is not null,
                        }
                    );
                }
                else if (ec.Kind == ConstraintKind.Primary)
                {
                    result.Add(
                        new ConstraintDef(
                            ConstraintIrKind.PrimaryKey,
                            cols,
                            null,
                            ec.SqlName ?? ConstraintNames.OfEntity(ec.Kind, table, cols)
                        )
                        {
                            IsNameWritten = ec.SqlName is not null,
                        }
                    );
                }
            }
        }

        return result.Count > 0 ? result : null;
    }

    // SQLite has no size, so a check holds it there (079). The bounds of a number are those of what PostgreSQL refuses,
    // which rounds it first: ten to the digits before the point, less half of the last digit after it.
    private static ConstraintDef SizeCheck(
        PropertyModel member,
        TypeSize size,
        string table,
        NamingConvention convention
    )
    {
        var col = EntityColumns.ValueColumn(member, convention);
        var column = new ColumnExpr(null, col, member.Stored);

        var condition = SizeCondition(column, size);

        return new ConstraintDef(
            ConstraintIrKind.Check,
            [col],
            condition,
            ConstraintNames.Of($"{table}_{col}", "size")
        )
        {
            Database = DatabaseName.Sqlite,
            IsOfSize = true,
        };
    }

    private static CheckCondition SizeCondition(ColumnExpr column, TypeSize size)
    {
        if (size.Scale is { } scale)
        {
            var bound = RoundedOut(size.Length, scale);

            return Bounds(
                column,
                (ComparisonOperator.Greater, "-" + bound),
                (ComparisonOperator.Less, bound)
            );
        }

        var length = size.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return Lengths(column, (ComparisonOperator.LessOrEqual, length));
    }

    // The least value that a numeric(p, s) rounds to ten to the p less s: '999.995' for (5, 2).
    private static string RoundedOut(int precision, int scale)
    {
        var whole = precision - scale;
        var nines = new string('9', whole);
        var fraction = new string('9', scale) + "5";

        return (whole == 0 ? "0" : nines) + "." + fraction;
    }

    private static ConstraintDef AllOrNone(
        string table,
        IReadOnlyList<string> columns,
        IReadOnlyList<PropertyModel> members,
        string reference
    )
    {
        // The columns are tested for NULL alone, so their types are not asked for.
        var type = GoodbType.From(members.First(x => x.Name == reference).DslType);

        return new ConstraintDef(
            ConstraintIrKind.Check,
            columns,
            new AllOrNoneCondition(
                new EquatableArray<ColumnExpr>([
                    .. columns.Select(x => new ColumnExpr(null, x, StoredType.Plain(type))),
                ])
            ),
            ConstraintNames.Of($"{table}_{string.Join("_", columns)}", "check")
        );
    }

    private static BoundCondition Bounds(
        ColumnExpr column,
        params (ComparisonOperator Operator, string Literal)[] bounds
    ) => new(column, AsBounds(bounds));

    private static EquatableArray<Bound> AsBounds(
        IReadOnlyList<(ComparisonOperator Operator, string Literal)> bounds
    ) => new([.. bounds.Select(x => new Bound(x.Operator, x.Literal))]);

    // '@length(n)' of a migration and '@length(n, n)' are that length, written alike (079); '@length(min, max)' is the
    // least and the most (066).
    private static LengthCondition LengthOf(ColumnExpr column, ConstraintModel constraint) =>
        constraint.Args.Count == 2 && constraint.Args[0].Value != constraint.Args[1].Value
            ? Lengths(
                column,
                (ComparisonOperator.GreaterOrEqual, Arg(constraint, 0)),
                (ComparisonOperator.LessOrEqual, Arg(constraint, 1))
            )
            : Lengths(column, (ComparisonOperator.Equal, Arg(constraint, 0)));

    private static LengthCondition Lengths(
        ColumnExpr column,
        params (ComparisonOperator Operator, string Literal)[] bounds
    ) => new(column, AsBounds(bounds));

    private static void AddCheck(
        List<ConstraintDef> result,
        ConstraintModel c,
        CheckCondition condition,
        string table,
        string col
    ) => result.Add(Check(c, condition, [col], ConstraintNames.OfMember(c.Kind, table, col)));

    // A '@check' of a member or of the entity, under the name that was written or else the derived one.
    private static ConstraintDef Check(
        ConstraintModel constraint,
        CheckCondition condition,
        IReadOnlyList<string> columns,
        string derivedName
    ) =>
        new(ConstraintIrKind.Check, columns, condition, constraint.SqlName ?? derivedName)
        {
            IsNameWritten = constraint.SqlName is not null,
            Database = constraint.Database,
        };

    // The argument of a constraint at a place.
    private static string Arg(ConstraintModel c, int place) =>
        c.Args.Count > place
            ? c.Args[place].Value
            : throw new System.InvalidOperationException(
                $"A '{c.Kind}' has no argument {place + 1}."
            );

    // A value column, with the value that an insert has for it when the command gives none.
    private static ColumnDef ValueColumn(
        PropertyModel p,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions,
        DeclaredFunctions functions
    )
    {
        return new ColumnDef(
            EntityColumns.ValueColumn(p, convention),
            GoodbType.From(p.DslType),
            !p.IsNullable,
            p.IsPrimary && !p.Constraints.Any(IsNamedKey),
            ColumnDefaults.Of(p),
            p.Name
        )
        {
            IsGenerated = p.IsGenerated,
            IsVersion = p.IsConcurrency,
            SessionDefault = SessionDefaultOf(p, sessions),
            CallDefault = functions.CallOf(p),
            ColumnType = p.ColumnType,
        };
    }

    private static IndexExpression? KeptExpressionOf(
        PropertyModel member,
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        DeclaredFunctions functions,
        NamingConvention convention
    ) =>
        member.Kept?.Expression is { } computation
            ? IndexedExpression
                .Of(entity, computation, members, functions, convention, RowValueHolder.Column)
                .Expression
            : null;

    private static SessionExpr? SessionDefaultOf(
        PropertyModel member,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        if (member.Default?.Session is not { } name)
        {
            return null;
        }

        var value = sessions.Named(name)!;

        return new SessionExpr(value.Setting, GoodbType.From(value.DslType));
    }

    private static bool IsNamedKey(ConstraintModel constraint) =>
        constraint.Kind == ConstraintKind.Primary && constraint.SqlName is not null;
}
