using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The computed members that a table keeps, as <c>@stored</c> says (116): each is a column that the database computes, of the
/// rows of every entity that has the member.
/// </summary>
internal static class KeptMembers
{
    /// <summary>
    /// The files, whose entities have their kept members. What a body reads is written out in the column, another kept
    /// member too: no entity that is read for it has one yet, and PostgreSQL takes none in the expression of another.
    /// </summary>
    public static IReadOnlyList<SchemaModel> Resolved(
        IReadOnlyList<SchemaModel> files,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var isAnyKept = files
            .SelectMany(x => x.TypeExtensions)
            .Any(x => x.Members.Any(y => y.Kept is not null));

        if (!isAnyKept)
        {
            return files;
        }

        var given = files.Select(x => WithMembers(x, _ => [])).ToList();

        // As the indexes are resolved: nothing is generated here, and no body has a query.
        var project = ProjectEntities.Gathered(
            given,
            new ProjectSettings(null, null, convention, new EquatableArray<FileLink>([]))
            {
                Database = database,
            }
        );

        return [.. given.Select(x => WithMembers(x, y => MembersOf(y, x, project)))];
    }

    /// <summary>The column of the member of that name, where the table of the entity keeps it; else null.</summary>
    public static PropertyModel? KeptMember(this EntityModel entity, string name) =>
        entity.KeptMembers.FirstOrDefault(x => x.Name == name && IsColumn(x));

    /// <summary>
    /// The entity as its table is: the kept members are among the others, and an index or a <c>unique</c> over one is over
    /// its column. What a replay of migrations has is this already.
    /// </summary>
    public static EntityModel WithKeptColumns(this EntityModel entity)
    {
        var kept = entity.KeptMembers.Where(IsColumn).ToList();

        if (kept.Count == 0)
        {
            return entity;
        }

        var names = new HashSet<string>(kept.Select(x => x.Name), StringComparer.Ordinal);
        var indexes = entity.Indexes.Select(x => OverColumns(x, names)).ToList();

        return entity with
        {
            Properties = new EquatableArray<PropertyModel>([.. entity.Properties, .. kept]),
            KeptMembers = new EquatableArray<PropertyModel>([]),
            Constraints = new EquatableArray<ConstraintModel>([
                .. entity.Constraints,
                .. indexes.Where(IsConstraint).Select(UniqueOf),
            ]),
            Indexes = new EquatableArray<IndexModel>([.. indexes.Where(x => !IsConstraint(x))]),
        };
    }

    /// <summary>
    /// The entity as the rows that a statement carries have it, which are the members of its type: a kept member is no column
    /// of them, and is computed from them where it is read.
    /// </summary>
    public static CatalogEntity WithoutKeptColumns(this CatalogEntity entity) =>
        entity with
        {
            Model = entity.Model with { KeptMembers = new EquatableArray<PropertyModel>([]) },
        };

    private static bool IsColumn(PropertyModel member) => member.Kept is { Expression: not null };

    private static IndexModel OverColumns(IndexModel index, HashSet<string> kept)
    {
        if (!index.Members.Concat(index.Include).Any(IsKept))
        {
            return index;
        }

        var members = index.Members.Select(AsColumn).ToList();
        var isNamed = !index.IsNameDerived || members.Any(x => x.IsExpression);

        return index with
        {
            Members = new EquatableArray<IndexMember>([.. members]),
            Include = new EquatableArray<IndexMember>([.. index.Include.Select(AsColumn)]),
            // A column gives the index its name, as that of every member does.
            SqlName = isNamed ? index.SqlName : null,
            IsNameDerived = isNamed && index.IsNameDerived,
        };

        bool IsKept(IndexMember member) =>
            member is { Computed: not null, IsWrittenOut: false } && kept.Contains(member.Name);

        IndexMember AsColumn(IndexMember member) => IsKept(member) ? member.AsColumn() : member;
    }

    // A 'unique' that took a computed member was made an index, since no constraint is over an expression.
    private static bool IsConstraint(IndexModel index) =>
        index.IsUnique
        && !index.HasExpression
        && index.Where is null
        && index.Sql is null
        && !index.AreNullsSame
        && !index.IsPostgreSqlOnly
        && !index.IsPrimary;

    private static ConstraintModel UniqueOf(IndexModel index) =>
        new(
            ConstraintKind.Unique,
            Args: default,
            new EquatableArray<string>([.. index.Members.Select(x => x.Name)]),
            Check: null,
            index.SqlName,
            index.Location
        )
        {
            Trait = index.Trait,
            IsNamedAsRule = index.IsNamedAsRule,
            IsAcrossTenants = index.IsAcrossTenants,
            TargetLocations = new EquatableArray<LocationInfo>([
                .. index.Members.Select(x => x.Location),
            ]),
        };

    private static SchemaModel WithMembers(
        SchemaModel file,
        Func<EntityModel, IReadOnlyList<PropertyModel>> membersOf
    ) =>
        file with
        {
            Entities = new EquatableArray<EntityModel>([
                .. file.Entities.Select(x =>
                    x with
                    {
                        KeptMembers = new EquatableArray<PropertyModel>([.. membersOf(x)]),
                    }
                ),
            ]),
        };

    private static IReadOnlyList<PropertyModel> MembersOf(
        EntityModel entity,
        SchemaModel file,
        ProjectEntities project
    )
    {
        var declared = project.Declarations.FirstOrDefault(x =>
            x.Module == file.ModuleName && x.Model.Name == entity.Name
        );

        // Where it does not go is said by KeptMemberRules.
        if (declared is null || entity.IsExternal || entity.LacksMembers)
        {
            return [];
        }

        var members = ComputedIndexMembers.NamedIn(entity, file, project);

        return
        [
            .. project
                .Functions.Written.RowMembers.Of(declared.SeenFrom(unitNamespace: string.Empty))
                .Where(x => x.Function.Kept is not null && x.Module == file.ModuleName)
                .Select(x => MemberOf(x, entity, declared, members, project))
                .OfType<PropertyModel>(),
        ];
    }

    private static PropertyModel? MemberOf(
        FunctionInModule member,
        EntityModel entity,
        ProjectEntity declared,
        IReadOnlyList<PropertyModel> members,
        ProjectEntities project
    )
    {
        // What is wrong with the body is said there.
        if (
            project.Functions.Written.Judged(member)
                is not { IsBroken: false, ResultType: { } type } judged
            || entity.HasMemberOf(member.Function.MemberName)
        )
        {
            return null;
        }

        var function = member.Function;

        return new PropertyModel(
            function.MemberName,
            type.Name,
            TypeMap.TryMap(type.Name, out var clr) ? clr : type.Name,
            IsNullable: judged.ResultCanBeNull,
            IsPrimary: false,
            IsConcurrency: false,
            NameOverride: function.Kept!.Column,
            NameLocation: function.Location
        )
        {
            Kept = ComputationOf(function, entity, declared, members, project),
        };
    }

    private static IndexComputation ComputationOf(
        WrittenFunction function,
        EntityModel entity,
        ProjectEntity declared,
        IReadOnlyList<PropertyModel> members,
        ProjectEntities project
    )
    {
        var computation = ComputedIndexMembers.ComputationOf(
            entity,
            declared,
            new IndexMember(function.MemberName, Descending: false, function.Location),
            members,
            project,
            RowValueHolder.Column
        );

        if (computation.Expression is not { } expression)
        {
            return computation;
        }

        var problem = IndexCallRules.ProblemOfColumn(
            entity,
            expression,
            members,
            new DeclaredFunctions(declared.Module, project.Functions.Find),
            project.Settings.Naming,
            project.Settings.Database
        );

        return problem is null ? computation : IndexComputation.Refused(problem);
    }

    private static bool HasMemberOf(this EntityModel entity, string name) =>
        entity.Properties.Any(x => x.Name == name)
        || entity.References.Any(x => x.Name == name)
        || entity.Collections.Any(x => x.Name == name);
}
