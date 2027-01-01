using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The members of an index that an <c>extension</c> computes of the row (106). Which a name is depends on every file, so the
/// linker marks those that some extension declares, and what each is over is found once the project is read.
/// </summary>
internal static class ComputedIndexMembers
{
    private const string NoFormInAMigration =
        "a migration has no form for a part of what it computes";

    /// <summary>The names of the members that the extensions of the files give the rows.</summary>
    public static HashSet<string> NamesIn(IEnumerable<SchemaModel> files) =>
        new(
            files
                .SelectMany(x => x.TypeExtensions)
                .SelectMany(x => x.Members)
                .Where(x => x.IsOfRows)
                .Select(x => x.MemberName),
            StringComparer.Ordinal
        );

    /// <summary>The entity, whose indexes say which of their members may be one of <paramref name="computed"/>.</summary>
    public static EntityModel Marked(EntityModel entity, HashSet<string> computed)
    {
        var constraints = entity
            .Constraints.Where(x =>
                x.Kind == ConstraintKind.Unique
                && x.Targets.Any(name => MayBeComputed(new IndexMember(name, false, x.Location)))
            )
            .ToList();

        var isNamed = entity.Indexes.Any(x => x.Members.Concat(x.Include).Any(MayBeComputed));

        if (constraints.Count == 0 && !isNamed)
        {
            return entity;
        }

        // No constraint is over an expression: such a 'unique' is an index, as one that calls a function is (101).
        var indexed = entity with
        {
            Constraints = new EquatableArray<ConstraintModel>([
                .. entity.Constraints.Where(x => !constraints.Contains(x)),
            ]),
            Indexes = new EquatableArray<IndexModel>([
                .. entity.Indexes,
                .. constraints.Select(UniqueIndexOf),
            ]),
        };

        return WithIndexMembers(
            indexed,
            (index, member) =>
                MayBeComputed(member) && !index.IsNoOverlap
                    ? member.ComputedAs(IndexComputation.Untold)
                    : member
        );

        bool MayBeComputed(IndexMember member) =>
            !member.IsExpression
            && computed.Contains(member.Name)
            && entity.Properties.All(x => x.Name != member.Name)
            && entity.References.All(x => x.Name != member.Name)
            && entity.Collections.All(x => x.Name != member.Name);
    }

    private static IndexModel UniqueIndexOf(ConstraintModel constraint) =>
        new(
            new EquatableArray<IndexMember>([
                .. constraint.Targets.Select(
                    (x, i) =>
                        new IndexMember(
                            x,
                            Descending: false,
                            i < constraint.TargetLocations.Count
                                ? constraint.TargetLocations[i]
                                : constraint.Location
                        )
                ),
            ]),
            IsUnique: true,
            Where: null,
            constraint.SqlName,
            constraint.Location
        )
        {
            IsAcrossTenants = constraint.IsAcrossTenants,
            IsNamedAsRule = constraint.IsNamedAsRule,
            Trait = constraint.Trait,
        };

    /// <summary>The files, with what each index is over where a member of it is computed.</summary>
    public static IReadOnlyList<SchemaModel> Resolved(
        IReadOnlyList<SchemaModel> files,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        if (!files.Any(x => x.Entities.Any(HasOne)))
        {
            return files;
        }

        // Nothing is generated here, so no namespace is asked for, nor are the views: an index reads the row of an entity,
        // and no body has a query.
        var project = ProjectEntities.Gathered(
            files,
            new ProjectSettings(null, null, convention, new EquatableArray<FileLink>([]))
            {
                Database = database,
            }
        );

        return
        [
            .. files.Select(x =>
                x with
                {
                    Entities = new EquatableArray<EntityModel>([
                        .. x.Entities.Select(y => HasOne(y) ? Resolved(y, x, project) : y),
                    ]),
                }
            ),
        ];
    }

    /// <summary>The computed members that the indexes name, each where it is named, for an editor.</summary>
    public static IEnumerable<ReadMember> ReadIn(ProjectEntities project) =>
        project.Declarations.SelectMany(declared =>
            declared
                .Model.Indexes.SelectMany(x => x.Members.Concat(x.Include))
                .Where(x => x.Computed is not null)
                .Select(x =>
                    (x.Location, Member: MemberOf(declared.SeenFrom(string.Empty), x.Name, project))
                )
                .Where(x => x.Member is not null)
                .Select(x => new ReadMember(x.Location, x.Member!))
        );

    private static FunctionInModule? MemberOf(
        CatalogEntity row,
        string name,
        ProjectEntities project
    ) => project.Functions.Written.RowMembers.Find(row, name);

    private static bool HasOne(EntityModel entity) =>
        entity.Indexes.Any(x => x.Members.Concat(x.Include).Any(y => y.Computed is not null));

    private static EntityModel Resolved(
        EntityModel entity,
        SchemaModel file,
        ProjectEntities project
    )
    {
        var declared = project.Declarations.FirstOrDefault(x =>
            x.Module == file.ModuleName && x.Model.Name == entity.Name
        );

        if (declared is null)
        {
            return entity;
        }

        var convention = project.Settings.Naming;
        var targets = ReferenceTargets.Of(file.Reachable);
        var members = NamedIn(entity, file, project);
        var table = EntityTables.Of(entity, EntityTables.SchemaOf(file, convention), convention);

        var resolved = WithIndexMembers(
            entity,
            (_, member) =>
                member.Computed is null ? member
                : entity.KeptMember(member.Name) is { Kept: { } kept }
                    ? member.ComputedAs(IndexComputation.OfKeptMember(kept))
                : member.ComputedAs(
                    ComputationOf(entity, declared, member, members, project, RowValueHolder.Index)
                )
        );

        // A migration writes an expression, which gives no name: the index has the one that is derived from the member.
        return resolved with
        {
            Indexes = new EquatableArray<IndexModel>([
                .. resolved.Indexes.Select(x =>
                    x.Members.Any(y => y.Computed is not null)
                        ? x with
                        {
                            SqlName = IndexDefinitions.NameOf(
                                entity,
                                x,
                                table.Name,
                                targets,
                                convention
                            ),
                            // Files that are read twice keep what was derived the first time.
                            IsNameDerived = x.IsNameDerived || x.SqlName is null,
                        }
                        : x
                ),
            ]),
        };
    }

    private static EntityModel WithIndexMembers(
        EntityModel entity,
        Func<IndexModel, IndexMember, IndexMember> change
    ) =>
        entity with
        {
            Indexes = new EquatableArray<IndexModel>([
                .. entity.Indexes.Select(index =>
                    index with
                    {
                        Members = new EquatableArray<IndexMember>([
                            .. index.Members.Select(x => change(index, x)),
                        ]),
                        Include = new EquatableArray<IndexMember>([
                            .. index.Include.Select(x => change(index, x)),
                        ]),
                    }
                ),
            ]),
        };

    /// <summary>What an expression over the rows of the entity may name: the members that its table keeps (116) too.</summary>
    public static IReadOnlyList<PropertyModel> NamedIn(
        EntityModel entity,
        SchemaModel file,
        ProjectEntities project
    ) =>
        EntityColumns.ConstraintMembers(
            entity.WithKeptColumns(),
            ReferenceTargets.Of(file.Reachable),
            project.Settings.Naming
        );

    /// <summary>What the computed member is as an expression over the members, or why nothing holds it.</summary>
    /// <param name="entity">The entity of the row.</param>
    /// <param name="declared">The same, as the project has it.</param>
    /// <param name="member">The name of the computed member, and where it stands.</param>
    /// <param name="members">What the expression may name.</param>
    /// <param name="project">The entities and the functions of the project.</param>
    /// <param name="holder">What is to hold the value.</param>
    public static IndexComputation ComputationOf(
        EntityModel entity,
        ProjectEntity declared,
        IndexMember member,
        IReadOnlyList<PropertyModel> members,
        ProjectEntities project,
        RowValueHolder holder
    )
    {
        var row = declared.SeenFrom(unitNamespace: string.Empty);
        var functions = project.Functions;

        if (MemberOf(row, member.Name, project) is not { } computed)
        {
            return IndexComputation.OfNoMember;
        }

        // What is wrong with the body is said there.
        if (functions.Written.Judged(computed).IsBroken)
        {
            return IndexComputation.Untold;
        }

        var (value, problem) = ReadAsAUnitDoes(computed, row, member.Location, project);

        if (value is null)
        {
            // What reads nothing of the row is computed for a row that is there, which nothing in it says.
            if (functions.Written.Judged(computed).ReadsOf(WrittenFunction.This) == 0)
            {
                return IndexComputation.Refused(IndexedExpression.ReadsNoMember);
            }

            return IndexComputation.Refused(problem!);
        }

        if (IndexedExpression.RefusalOf(value, holder) is { } refusal)
        {
            return IndexComputation.Refused(refusal);
        }

        var written = new RowExpression(
            members,
            project.Settings.Naming,
            x => ModuleOf(x, declared.Module, functions),
            member.Location
        ).Of(value);

        if (written is null || Migrated(written) is not { } read)
        {
            return IndexComputation.Refused(NoFormInAMigration);
        }

        var ofTheMigration = IndexedExpression.Of(
            entity,
            read,
            members,
            new DeclaredFunctions(declared.Module, functions.Find),
            project.Settings.Naming,
            holder
        );

        // The index is made of what the migration says, and a unit searches by what the body says: one text, or none.
        return ofTheMigration.Expression is { } index && IndexedExpression.IsSame(index.Sql, value)
            ? IndexComputation.Of(read)
            : IndexComputation.Refused(
                ofTheMigration.Problem is { } why
                    ? $"{NoFormInAMigration}: {why}"
                    : NoFormInAMigration
            );
    }

    // As the file of a migration is read, so that what it says is what is held to the body.
    private static Expression? Migrated(Expression expression)
    {
        var problems = new List<DiagnosticInfo>();
        var tokens = new TokenStream(string.Empty, $"({ExpressionText.Of(expression)})", problems);
        var read = tokens.ReadExpressionOfIndex();

        return problems.Count == 0 && tokens.IsAtEnd ? read : null;
    }

    private static (SqlExpr? Value, string? Problem) ReadAsAUnitDoes(
        FunctionInModule computed,
        CatalogEntity row,
        LocationInfo location,
        ProjectEntities project
    )
    {
        var name = computed.Function.Name;
        var called = new CalledFunctions();
        var problems = new List<DiagnosticInfo>();

        var unit = new UnitContext(
            name,
            WrittenFunction.This,
            row,
            new EquatableArray<QueryParameter>([]),
            new EntityCatalog(project, unitNamespace: string.Empty),
            project.Settings.Naming,
            computed.Module,
            called
        );

        var scope = new IndexedRowScope(
            name,
            new UnitScope(unit, problems),
            project.Settings.Database,
            problems
        );

        var value = new FunctionCallTranslator(
            scope,
            new PredicateTranslator(scope),
            new CallSite(name, computed.Module, project.Functions, called)
        ).MemberOfRow(
            computed,
            new BodyRow(
                new EquatableArray<NameSegment>([new NameSegment(WrittenFunction.This, location)]),
                IsConditional: false,
                location
            ),
            canBeMissing: false,
            new NameExpression(
                new EquatableArray<NameSegment>([
                    new NameSegment(WrittenFunction.This, location),
                    new NameSegment(computed.Function.MemberName, location),
                ]),
                location
            )
            {
                // It is said of the index, by 'ReadIn'.
                IsOfBody = true,
            }
        );

        if (value is not null)
        {
            return (OfTheTable(value.Sql), null);
        }

        return (
            null,
            scope.HoldsAValue
                ? "it reads more than once what a function of the database gives, which a query computes once in a place of its own"
                : problems.FirstOrDefault()?.Message ?? "nothing is computed of it here"
        );
    }

    // An index has no alias, nothing around its expression, and no key to compare.
    private static SqlExpr OfTheTable(SqlExpr sql)
    {
        var columns = new SqlRewriter(x => new ColumnExpr(null, x.Column, x.Stored))
        {
            ReplacesColumnsOfNoSource = true,
        }.Rewrite(sql);

        return columns is GroupExpr group ? group.Inner : columns;
    }

    // A name of the language is its own in a migration, where nothing says what the module declares.
    private static string? ModuleOf(
        DatabaseFunction function,
        string module,
        ProjectFunctions functions
    )
    {
        var declaring = functions.ModuleOf(function);

        return declaring == module && LanguageFunctions.Find(function.Name) is null
            ? null
            : declaring;
    }
}
