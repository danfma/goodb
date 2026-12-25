using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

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
        EntityModel entity,
        string schema,
        NamingConvention convention,
        IReadOnlyList<EntityModel> declared
    )
    {
        var refPkDslTypes = EntityColumns.KeyTypes(declared);
        var tableRef = EntityTables.Of(entity, schema, convention);
        var ddlColumns = entity.Properties.Select(p => ValueColumn(p, convention)).ToList();

        foreach (var reference in EntityColumns.ToOne(entity))
        {
            ddlColumns.Add(
                new ColumnDef(
                    EntityColumns.ForeignKeyColumn(reference, convention),
                    GoodbType.From(EntityColumns.ForeignKeyDslType(reference, refPkDslTypes)),
                    reference.IsRequired,
                    false,
                    Member: reference.Name
                )
            );
        }

        return TableConstraints.Declare(
            new CreateTableStatement(
                tableRef,
                ddlColumns,
                BuildTableConstraints(
                    entity,
                    EntityColumns.ConstraintMembers(entity, refPkDslTypes, convention),
                    convention
                ),
                ForeignKeys.Of(entity, declared, schema, convention)
            )
        );
    }

    // Feature 012 (Slice 2): lower member-level constraints to table-level DDL constraints.
    // Covered here: `unique` → UNIQUE; numeric bounds + length → CHECK. `primary`/`concurrency` stay
    // on the column (handled above). `one_of`/`regex`/`check`-expr + entity-level constraints are not
    // yet lowered (later slices). What a check holds is a CheckCondition, whose text each renderer writes.
    private static List<ConstraintDef>? BuildTableConstraints(
        EntityModel entity,
        IReadOnlyList<PropertyModel> members,
        NamingConvention convention
    )
    {
        var result = new List<ConstraintDef>();
        var table = EntityTables.NameOf(entity, convention);
        var colByMember = new Dictionary<string, string>();
        foreach (var p in members)
        {
            colByMember[p.Name] = EntityColumns.ValueColumn(p, convention);
        }

        foreach (var property in entity.Properties)
        {
            if (property.Constraints.Count == 0)
            {
                continue;
            }

            var col = EntityColumns.ValueColumn(property, convention);
            var column = new ColumnExpr(null, col, GoodbType.From(property.DslType));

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
                                c.SqlName ?? ConstraintNames.Of($"{table}_{col}", "key")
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
                            col,
                            "max"
                        );

                        break;
                    case ConstraintKind.Min:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.GreaterOrEqual, Arg(c, 0))),
                            table,
                            col,
                            "min"
                        );

                        break;
                    case ConstraintKind.MaxExclusive:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.Less, Arg(c, 0))),
                            table,
                            col,
                            "maxx"
                        );

                        break;
                    case ConstraintKind.MinExclusive:
                        AddCheck(
                            result,
                            c,
                            Bounds(column, (ComparisonOperator.Greater, Arg(c, 0))),
                            table,
                            col,
                            "minx"
                        );

                        break;
                    case ConstraintKind.MaxLength:
                        AddCheck(
                            result,
                            c,
                            new LengthCondition(column, ComparisonOperator.LessOrEqual, Arg(c, 0)),
                            table,
                            col,
                            "maxlen"
                        );

                        break;
                    case ConstraintKind.MinLength:
                        AddCheck(
                            result,
                            c,
                            new LengthCondition(
                                column,
                                ComparisonOperator.GreaterOrEqual,
                                Arg(c, 0)
                            ),
                            table,
                            col,
                            "minlen"
                        );

                        break;
                    case ConstraintKind.Length:
                        AddCheck(
                            result,
                            c,
                            new LengthCondition(column, ComparisonOperator.Equal, Arg(c, 0)),
                            table,
                            col,
                            "len"
                        );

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
                            col,
                            "range"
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
                            col,
                            "oneof"
                        );

                        break;
                    case ConstraintKind.Regex:
                        result.Add(
                            new ConstraintDef(
                                ConstraintIrKind.Regex,
                                [col],
                                new PatternCondition(
                                    c.Args.Count > 0 ? c.Args[0].Value : string.Empty
                                ),
                                c.SqlName ?? ConstraintNames.Of($"{table}_{col}", "regex")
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
                            col,
                            "check"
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
                            ConstraintNames.Of(table, "check")
                        )
                    );

                    continue;
                }

                if (ec.Targets.Count == 0)
                {
                    continue;
                }

                var cols = new List<string>();
                var resolved = true;
                foreach (var t in ec.Targets)
                {
                    if (colByMember.TryGetValue(t, out var cc))
                    {
                        cols.Add(cc);
                    }
                    else
                    {
                        resolved = false;
                    }
                }

                if (!resolved || cols.Count == 0)
                {
                    continue;
                }

                var joined = string.Join("_", cols);
                if (ec.Kind == ConstraintKind.Unique)
                {
                    result.Add(
                        new ConstraintDef(
                            ConstraintIrKind.Unique,
                            cols,
                            null,
                            ec.SqlName ?? ConstraintNames.Of($"{table}_{joined}", "key")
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
                            ec.SqlName ?? KeyName(table, cols.Count)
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

    private static BoundCondition Bounds(
        ColumnExpr column,
        params (ComparisonOperator Operator, string Literal)[] bounds
    ) =>
        new(
            column,
            new EquatableArray<Bound>([.. bounds.Select(x => new Bound(x.Operator, x.Literal))])
        );

    private static void AddCheck(
        List<ConstraintDef> result,
        ConstraintModel c,
        CheckCondition condition,
        string table,
        string col,
        string suffix
    ) => result.Add(Check(c, condition, [col], ConstraintNames.Of($"{table}_{col}", suffix)));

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
        };

    // The argument of a constraint at a place; "0" when absent.
    private static string Arg(ConstraintModel c, int place) =>
        c.Args.Count > place ? c.Args[place].Value : "0";

    // A value column, with the value that an insert has for it when the command gives none.
    private static ColumnDef ValueColumn(PropertyModel p, NamingConvention convention)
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
        };
    }

    // A key of one column has the name PostgreSQL would give it on the column, wherever it is declared.
    private static string KeyName(string table, int columns) =>
        columns == 1 ? ConstraintNames.OfColumnKey(table) : ConstraintNames.Of(table, "pkey");

    private static bool IsNamedKey(ConstraintModel constraint) =>
        constraint.Kind == ConstraintKind.Primary && constraint.SqlName is not null;
}
