using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>Takes the shape of an entity from the table that the generator lowers it to.</summary>
internal static class EntityShapes
{
    // What stands for the name of an index that was given none.
    private const string DerivedName = "(derived)";

    /// <param name="declared">An entity that passed the rules of a schema.</param>
    /// <param name="module">The name of its module.</param>
    /// <param name="moduleSchema">The database schema of the module.</param>
    /// <param name="targets">The entities that its references reach.</param>
    /// <param name="convention">The naming convention.</param>
    /// <param name="sessions">The session values that the entity may read.</param>
    /// <param name="functions">The functions of the module.</param>
    /// <param name="target">The databases that the schema runs on (077).</param>
    public static EntityShape Of(
        EntityModel declared,
        string module,
        string moduleSchema,
        ReferenceTargets targets,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions,
        DeclaredFunctions functions,
        TargetDatabase target
    )
    {
        // The columns that the table keeps of computed members (116) are members of it as the others are.
        var entity = declared.WithKeptColumns();

        var table = TableLowering.BuildCreateTable(
            entity,
            moduleSchema,
            convention,
            targets,
            sessions,
            functions
        );

        var byColumn = table
            .Columns.Where(x => x.Member is not null)
            .ToDictionary(x => x.Name, x => x.Member!);

        var members = table
            .Columns.Where(x => x.Member is not null)
            .GroupBy(x => x.Member!)
            .Select(x => MemberOf(entity, module, [.. x], byColumn, targets, convention))
            .Concat(AllSharedReferences(entity, targets, convention))
            .ToList();

        var constraints = Constraints(entity, table, byColumn, targets, convention).ToList();

        var ownColumns = OwnColumnsOf(entity, targets, convention);

        return new EntityShape(
            module,
            entity,
            table.Table,
            target.IsPostgreSqlAlone() ? null : SqliteRenderer.TableName(table.Table),
            members,
            constraints,
            targets
        )
        {
            OwnColumns = ownColumns,
            ColumnsByName = EntityColumns.ColumnsByMember(
                entity,
                x => targets.ColumnsOf(entity, x, convention),
                convention
            ),
            CollectionTables =
            [
                .. SourceGeneration
                    .Schema.CollectionTables.Of(entity)
                    .Select(x => EntityTables.Of(x, moduleSchema, convention)),
            ],
            ForeignKeys = table.ForeignKeys ?? [],
            CollectionForeignKeys =
            [
                .. SourceGeneration
                    .Schema.CollectionTables.Of(entity)
                    .Select(x => ForeignKeys.Of(x, targets, moduleSchema, convention)),
            ],
            Indexes = WithRepeats([
                .. Indexes(
                    entity,
                    module,
                    table.Table.Name,
                    byColumn,
                    targets,
                    convention,
                    functions
                ),
            ]),
            Database = target,
        };
    }

    // What is one index is compared once, and still knows each declaration that a replay has of it.
    private static IReadOnlyList<ComparedIndex> WithRepeats(IReadOnlyList<ComparedIndex> declared)
    {
        var kept = IndexDefinitions.WithoutRepeats(
            declared,
            x => x.Name != DerivedName && !x.Declaration.IsNameDerived,
            IsSameIndex
        );

        return
        [
            .. kept.Select(x =>
                x with
                {
                    Repeats =
                    [
                        .. declared
                            .Where(y => !kept.Contains(y) && IsSameIndex(y, x))
                            .Select(y => y.Declaration),
                    ],
                }
            ),
        ];

        static bool IsSameIndex(ComparedIndex first, ComparedIndex second) =>
            first.SaysTheSameAs(second)
            && SqliteNameComparer.Instance.Equals(first.DatabaseName, second.DatabaseName);
    }

    private static Dictionary<string, ReferenceOwnColumn> OwnColumnsOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var result = new Dictionary<string, ReferenceOwnColumn>(System.StringComparer.Ordinal);

        foreach (var reference in EntityColumns.ToOne(entity))
        {
            var own = targets.ColumnsOf(entity, reference, convention).Own();

            if (own.Count == 1)
            {
                result[reference.Name] = new ReferenceOwnColumn(
                    own[0].DslType,
                    own[0].ColumnType,
                    own[0].Size
                );
            }
        }

        return result;
    }

    // Each declaration by itself, so that what it lowers to is told from what another does.
    private static IEnumerable<ComparedIndex> Indexes(
        EntityModel entity,
        string module,
        string table,
        Dictionary<string, string> byColumn,
        ReferenceTargets targets,
        NamingConvention convention,
        DeclaredFunctions functions
    )
    {
        foreach (var declaration in entity.Indexes)
        {
            // A migration may name the module of the entity in a call, which the schema leaves out (101).
            var seen = SchemaCallModules.SeenFrom(declaration, module);
            var alone = entity with { Indexes = new EquatableArray<IndexModel>([seen]) };

            // A schema or a replay with an index that no database takes is refused before it is compared.
            if (
                IndexDefinitions.Of(alone, table, targets, convention, functions)
                is not [var index, ..]
            )
            {
                var members = string.Join(", ", declaration.Members.Select(x => x.Name));

                throw new System.InvalidOperationException(
                    $"No database takes index({members}) of '{module}.{entity.Name}'."
                );
            }

            // A call is what the schema writes: a function that is another one in the database is altered by itself.
            var said = IndexDefinitions.Said(
                index,
                x => byColumn[x],
                x => SaidOf(x.Expression!, byColumn),
                ConditionOf(index, byColumn)
            );

            yield return new ComparedIndex(
                $"{index.IsPostgreSqlOnly}|{said}",
                index.IsNameWhole ? index.Name : DerivedName,
                index.Name,
                declaration
            )
            {
                PartLayout = PartLayout(index.Columns, byColumn),
                HeldParts = HeldParts(
                    entity,
                    [
                        .. index.Columns.SelectMany(x => x.ReadColumns),
                        .. ColumnsReadBy(index.Condition),
                    ],
                    targets,
                    convention
                ),
            };
        }
    }

    // The members say the rest: a layout is told only where they do not tell it.
    private static EquatableArray<string> PartLayout(
        IReadOnlyList<IndexColumn> key,
        Dictionary<string, string> byColumn
    )
    {
        var layout = PartLayout([.. key.Select(x => x.Column).OfType<string>()], byColumn);

        // The member of a column, and a call by itself.
        string MemberOf(IndexColumn x) =>
            x.Column is { } column ? byColumn[column] : SaidOf(x.Expression!, byColumn);

        var hasMixedDirections = key.GroupBy(MemberOf)
            .Any(x => x.Select(y => y.Descending).Distinct().Count() > 1);

        return layout.Count == 0 && !hasMixedDirections
            ? layout
            : new([
                .. key.Select(x =>
                    (
                        x.Column is { } column
                            ? Label(column, byColumn)
                            : SaidOf(x.Expression!, byColumn)
                    ) + (x.Descending ? " desc" : string.Empty)
                ),
            ]);
    }

    // What an extension computes is compared by what the databases are given (106), as a condition is: another body that
    // gives the same SQL is the same index.
    private static string SaidOf(IndexExpression expression, Dictionary<string, string> byColumn)
    {
        if (!expression.IsComputed)
        {
            return expression.Written;
        }

        var key = IndexColumn.Over(expression, descending: false);

        return Relabelled(PostgreSqlRenderer.Instance.IndexKey(key), byColumn)
            + "\n"
            + Relabelled(SqliteRenderer.Instance.IndexKey(key), byColumn);
    }

    // SQL is compared as it is written: nothing of it is read.
    private static string ConditionOf(IndexDef index, Dictionary<string, string> byColumn)
    {
        if (index.Condition is not ExpressionCondition condition)
        {
            return index.Condition is SqlCondition sql ? $"sql\n{sql.Sql.Value}" : string.Empty;
        }

        var ofPostgreSql = Relabelled(
            PostgreSqlRenderer.Instance.IndexCondition(condition),
            byColumn
        );

        return index.IsPostgreSqlOnly
            ? ofPostgreSql
            : ofPostgreSql
                + "\n"
                + Relabelled(SqliteRenderer.Instance.IndexCondition(condition), byColumn);
    }

    // All-shared references own no column in table.Columns yet still declare a foreign key (086).
    private static IEnumerable<MemberShape> AllSharedReferences(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        EntityColumns
            .ToOne(entity)
            .Where(x => targets.ColumnsOf(entity, x, convention).Own().Count == 0)
            .Select(reference => new MemberShape(
                reference.Name,
                Column: null,
                reference.TargetWrittenIn(entity.Module),
                IsReference: true,
                IsNullable: !reference.IsRequired,
                Default: null,
                IsGenerated: false,
                IsConcurrency: false
            )
            {
                KeyParts = KeyPartsOf(reference),
                DeleteRule = reference.DeleteRule,
                CheckTime = reference.CheckTime,
                ForeignKeyName = reference.ForeignKeyName?.Name.Value,
            });

    // A reference to a key of several is one member over all of its columns.
    private static MemberShape MemberOf(
        EntityModel entity,
        string module,
        IReadOnlyList<ColumnDef> columns,
        Dictionary<string, string> byColumn,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var column = columns[0];
        var name = column.Member!;
        var reference = entity.References.FirstOrDefault(x => x.Name == name);

        var all = reference is not null ? targets.ColumnsOf(entity, reference, convention) : [];

        var own = all.Own();
        var isOfSeveral =
            reference is not null
            && ReferredKey.IsNamedByParts(reference, targets.Target(reference), all);

        var property = entity.Properties.FirstOrDefault(x => x.Name == name);

        return new MemberShape(
            name,
            column.Name,
            reference is null ? property!.DslType : reference.TargetWrittenIn(entity.Module),
            reference is not null,
            !column.NotNull,
            column.Default,
            column.IsGenerated,
            property?.IsConcurrency ?? false
        )
        {
            SessionDefault = property?.Default?.Session?.Written,
            CallDefault = property?.Default is { Call: not null }
                ? property.Default.SeenFrom(module).Text
                : null,
            Computed = column.Kept is { } kept ? SaidOf(kept, byColumn) : null,
            ColumnType = property?.ColumnType,
            Size = property?.Size,
            Parts = isOfSeveral
                ? new EquatableArray<KeptPart>([
                    .. own.Select(x => new KeptPart(
                        x.Column,
                        x.Referenced,
                        x.DslType,
                        x.Suffix(convention)
                    )
                    {
                        ColumnType = x.ColumnType,
                    }),
                ])
                : new EquatableArray<KeptPart>([]),
            KeyParts = KeyPartsOf(reference),
            OwnReferenced = new EquatableArray<string>([.. own.Select(x => x.Referenced)]),
            DeleteRule = reference?.DeleteRule ?? ForeignKeyDeleteRule.None,
            CheckTime = reference?.CheckTime ?? ForeignKeyCheckTime.Statement,
            ForeignKeyName = reference?.ForeignKeyName?.Name.Value,
        };
    }

    // In canonical order: the order written in `by (…)` changes neither the foreign key nor the schema.
    private static EquatableArray<string> KeyPartsOf(ReferenceModel? reference) =>
        new([
            .. (reference?.KeyParts ?? [])
                .Select(x => x.Written)
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ]);

    private static IEnumerable<ComparedConstraint> Constraints(
        EntityModel entity,
        CreateTableStatement table,
        Dictionary<string, string> byColumn,
        ReferenceTargets targets,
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

        // The check that keeps the columns of an optional reference together is what the reference says, not a rule
        // of its own.
        foreach (
            var definition in (table.TableConstraints ?? []).Where(x =>
                x.Condition is not AllOrNoneCondition && !x.IsOfSize
            )
        )
        {
            yield return ShapeOf(entity, definition, byColumn, targets, convention);
        }
    }

    private static ComparedConstraint ShapeOf(
        EntityModel entity,
        ConstraintDef definition,
        Dictionary<string, string> byColumn,
        ReferenceTargets targets,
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
                entity.NameOf(x.Constraint, x.Owner, targets, convention) == definition.Name
                && x.Constraint.Database == definition.Database
                && MayBe(x.Constraint.Kind, role)
            );

        var derived = constraint is null
            ? null
            : entity.NameOf(constraint with { SqlName = null }, owner, targets, convention);

        return new ComparedConstraint(
            role,
            definition.Columns.Count > 0 || constraint is null
                ? Members(definition.Columns, byColumn)
                : NamedBy(
                    constraint,
                    byColumn.Values.Concat(EntityColumns.ToOne(entity).Select(x => x.Name))
                ),
            ConditionOf(definition, byColumn),
            derived == definition.Name ? Derived(constraint!.Kind) : definition.Name,
            definition.Name,
            constraint
        )
        {
            PartLayout = PartLayout(definition.Columns, byColumn),
            HeldParts = HeldParts(
                entity,
                [.. definition.Columns, .. ColumnsReadBy(definition.Condition)],
                targets,
                convention
            ),
        };
    }

    // The columns that a condition in GoodbQL reads; one of any other kind names no part.
    private static List<string> ColumnsReadBy(CheckCondition? condition)
    {
        var columns = new List<string>();

        if (condition is ExpressionCondition { Expression: var expression })
        {
            SqlInspect.Any(
                expression,
                x =>
                {
                    if (x is ColumnExpr column)
                    {
                        columns.Add(column.Column);
                    }

                    return false;
                }
            );
        }

        return columns;
    }

    private static EquatableArray<string> HeldParts(
        EntityModel entity,
        IReadOnlyList<string> columns,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var parts = EntityColumns
            .ToOne(entity)
            .SelectMany(x => targets.ColumnsOf(entity, x, convention).Own())
            .ToDictionary(x => x.Column, x => x.Part ?? string.Empty);

        return new([
            .. columns.Select(x => parts.TryGetValue(x, out var part) ? part : string.Empty),
        ]);
    }

    // Members alone do not tell a whole reference from one of its parts, one part from another, nor their order.
    private static EquatableArray<string> PartLayout(
        IReadOnlyList<string> columns,
        Dictionary<string, string> byColumn
    )
    {
        var isWhole = ColumnsOfComposites(byColumn)
            .Values.All(own =>
                !own.Any(columns.Contains)
                || columns.SkipWhile(x => x != own[0]).Take(own.Count).SequenceEqual(own)
            );

        return isWhole ? new([]) : new([.. columns.Select(x => Label(x, byColumn))]);
    }

    // A column of a reference of several is told by its own name, and any other by its member, whatever it is called.
    private static string Label(string column, Dictionary<string, string> byColumn) =>
        ColumnsOfComposites(byColumn).ContainsKey(byColumn[column]) ? column : byColumn[column];

    // The columns of each reference that has several of its own.
    private static Dictionary<string, List<string>> ColumnsOfComposites(
        Dictionary<string, string> byColumn
    ) =>
        byColumn
            .GroupBy(x => x.Value, x => x.Key)
            .Where(x => x.Count() > 1)
            .ToDictionary(x => x.Key, x => x.ToList());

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
                .Distinct()
                .Where(x => MemberDeclarations.Names(constraint, x))
                .Order(System.StringComparer.Ordinal),
        ]);

    private static string Derived(ConstraintKind kind) => $"(derived {kind})";

    private static EquatableArray<string> Members(
        IReadOnlyList<string> columns,
        Dictionary<string, string> byColumn
    ) => new([.. columns.Select(x => byColumn[x]).Distinct()]);

    // What a check holds rows to in each database that has it. SQL is taken as it is written, whatever the columns of
    // the table are called (061).
    private static string ConditionOf(
        ConstraintDef definition,
        Dictionary<string, string> byColumn
    ) =>
        definition.Condition switch
        {
            null => string.Empty,
            SqlCondition x => $"sql {definition.Database?.Value}\n{x.Sql.Value}",
            _ => ConditionIn(PostgreSqlRenderer.Instance, definition, byColumn)
                + "\n"
                + ConditionIn(SqliteRenderer.Instance, definition, byColumn),
        };

    private static string ConditionIn(
        ISqlDialectRenderer database,
        ConstraintDef definition,
        Dictionary<string, string> byColumn
    ) =>
        definition.IsIn(database.Database)
            ? Relabelled(database.CheckCondition(definition), byColumn)
            : string.Empty;

    // The condition with the member of each quoted column in its place, or with the column where the member has several
    // (096). What stands in a text literal is left.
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
                quote == '"' && byColumn.ContainsKey(content) ? Label(content, byColumn) : content;

            relabelled.Append(quote).Append(member).Append(quote);
            at = end + 1;
        }

        return relabelled.ToString();
    }
}
