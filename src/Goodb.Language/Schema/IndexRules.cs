using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a database could not create of the indexes of an entity (063).</summary>
internal static class IndexRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        if (entity.Indexes.Count == 0)
        {
            return [];
        }

        var members = EntityColumns.ConstraintMembers(entity, referred, convention);

        var columns = EntityColumns.ColumnsByMember(
            entity,
            x => referred.ColumnsOf(entity, x, convention),
            convention
        );

        var nullable = EntityColumns.NullableColumns(
            entity,
            x => referred.ColumnsOf(entity, x, convention),
            convention
        );

        var diagnostics = new List<DiagnosticInfo>();

        foreach (var index in entity.Indexes)
        {
            // Nothing makes it (049). A partial unique index may be in the table, and is what 'on conflict' is told of.
            if (entity.IsExternal && !index.IsUnique)
            {
                diagnostics.Add(OfExternal(entity, index));

                continue;
            }

            var before = diagnostics.Count;

            if (index.IsNoOverlap)
            {
                diagnostics.AddRange(
                    NoOverlapRules.Problems(
                        entity,
                        index,
                        members,
                        columns,
                        x => referred.ColumnsOf(entity, x, convention),
                        database
                    )
                );
            }
            else
            {
                diagnostics.AddRange(
                    MemberProblems(entity, index, members, columns, convention, database)
                );
            }

            // What is said of the options would be said of members that cannot be there.
            if (diagnostics.Count == before && !index.IsNoOverlap)
            {
                diagnostics.AddRange(OptionProblems(entity, index, columns));

                if (
                    index.AreNullsSame
                    && index.Members.All(x => x.Computed is null)
                    && !index
                        .Members.SelectMany(x => x.ReadNames)
                        .SelectMany(x => columns[x])
                        .Any(nullable.Contains)
                )
                {
                    diagnostics.Add(NullsOfNone(entity, index));
                }
            }

            // Those of a schema are judged once the extensions of the project are known (IndexCallRules).
            if (diagnostics.Count == before && index.Members.Any(x => x.IsWrittenOut))
            {
                diagnostics.AddRange(
                    ComputedKeyRules.Problems(entity, index, referred, convention)
                );
            }

            if (index.Where is not null)
            {
                CheckDefinition.ConditionOfIndex(
                    index,
                    entity.Name,
                    members,
                    convention,
                    database,
                    diagnostics,
                    declaring: entity
                );
            }
        }

        return diagnostics;
    }

    private static IEnumerable<DiagnosticInfo> MemberProblems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        // What the key brings is known once its own problems are read, which come first.
        var keyColumns = new Dictionary<string, string>(System.StringComparer.Ordinal);

        return KeyProblems(entity, index, members, columns, keyColumns, convention, database)
            .Concat(IncludeProblems(entity, index, members, columns, keyColumns, database));
    }

    /// <summary>The problems of the members of the key, which leave each column in <paramref name="keyColumns"/>.</summary>
    private static IEnumerable<DiagnosticInfo> KeyProblems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        Dictionary<string, string> keyColumns,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var keyNames = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var member in index.Members)
        {
            // What a schema computes is judged once the extensions of the project are known, and an expression that calls
            // a function once the functions are (IndexCallRules).
            if (member.Computed is not null)
            {
                if (member.IsWrittenOut && index.SqlName is null)
                {
                    yield return Refused(
                        member.Location,
                        "an index over an expression takes a name, as in 'name: \"sale_net_idx\"'"
                    );
                }

                if (
                    member is { IsWrittenOut: true, Computed.Expression: { } computation }
                    && !member.Calls.Any(x => x.IsOfTheDatabase)
                    && IndexCallRules.ProblemOfComputation(
                        entity,
                        index,
                        computation,
                        members,
                        new DeclaredFunctions(entity.Module ?? string.Empty, (_, _) => null),
                        convention,
                        database
                    )
                        is { } why
                )
                {
                    yield return Unusable(entity, member, why);
                }

                if (!keyNames.Add(member.Name))
                {
                    yield return Unusable(entity, member, "it is named twice");
                }

                continue;
            }

            if (member.Call is not null)
            {
                foreach (var refused in ProblemsOfCall(entity, member, members))
                {
                    yield return refused;
                }

                if (!keyNames.Add(member.Name))
                {
                    yield return Unusable(entity, member, "it is named twice");
                }

                continue;
            }

            if (ProblemOfMember(entity, member, members, columns, database) is { } problem)
            {
                yield return problem;

                continue;
            }

            if (!keyNames.Add(member.Name))
            {
                yield return Unusable(entity, member, "it is named twice");

                continue;
            }

            var memberColumns = columns[member.Name];

            if (AlreadyBrought(entity, member, memberColumns, keyColumns) is { } redundant)
            {
                yield return redundant;

                continue;
            }

            RecordColumns(memberColumns, member.Name, keyColumns);
        }
    }

    // What the function takes is judged once the functions of the project are known (IndexCallRules).
    private static IEnumerable<DiagnosticInfo> ProblemsOfCall(
        EntityModel entity,
        IndexMember member,
        IReadOnlyList<PropertyModel> members
    )
    {
        var names = member.Call!.Arguments.OfType<NameExpression>().ToList();

        if (names.Count == 0)
        {
            yield return Unusable(
                entity,
                member,
                "it names no member, and so gives every row the same value"
            );
        }

        foreach (var name in names)
        {
            var isReference = entity.References.Any(x => x.Name == name.Path);

            if (isReference || entity.Collections.Any(x => x.Name == name.Path))
            {
                yield return Unusable(
                    entity,
                    member,
                    $"a function takes a value of the row, and '{name.Path}' is a "
                        + (isReference ? "reference" : "collection with a table of its own")
                );
            }
            else if (members.All(x => x.Name != name.Path))
            {
                yield return new DiagnosticInfo(
                    DiagnosticDescriptors.ConstraintUnknownMember,
                    name.Location,
                    new EquatableArray<string>([name.Path, entity.Name])
                );
            }
        }
    }

    /// <summary>The problems of the members of <c>include:</c>, given what the key already brings.</summary>
    private static IEnumerable<DiagnosticInfo> IncludeProblems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        Dictionary<string, string> keyColumns,
        TargetDatabase database
    )
    {
        var includeNames = new HashSet<string>(System.StringComparer.Ordinal);
        var includeColumns = new Dictionary<string, string>(System.StringComparer.Ordinal);

        foreach (var member in index.Include)
        {
            // Said once the extensions of the project are known (IndexCallRules).
            if (member.Computed is not null)
            {
                continue;
            }

            if (member.IsPart)
            {
                yield return Refused(
                    member.Location,
                    $"'include:' takes whole members, and '{member.Name}' of '{entity.Name}' is a part of one; "
                        + $"write '{PartName.MemberOf(member.Name)}', or name the part in the key of the index"
                );

                continue;
            }

            if (ProblemOfMember(entity, member, members, columns, database) is { } problem)
            {
                yield return problem;

                continue;
            }

            if (!includeNames.Add(member.Name))
            {
                yield return Unusable(entity, member, "it is named twice");

                continue;
            }

            var memberColumns = columns[member.Name];

            if (memberColumns.All(keyColumns.ContainsKey))
            {
                yield return Refused(
                    member.Location,
                    $"'{member.Name}' of '{entity.Name}' is in the key of the index, so 'include:' does not take it"
                );

                continue;
            }

            if (
                AlreadyBrought(entity, member, memberColumns, keyColumns, includeColumns) is
                { } redundant
            )
            {
                yield return redundant;

                continue;
            }

            RecordColumns(memberColumns, member.Name, includeColumns, keyColumns);
        }
    }

    /// <summary>What no index takes of a member, or null.</summary>
    public static DiagnosticInfo? ProblemOfMember(
        EntityModel entity,
        IndexMember member,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns,
        TargetDatabase database
    )
    {
        if (entity.Collections.Any(x => x.Name == member.Name))
        {
            return Unusable(
                entity,
                member,
                "it is a collection with a table of its own, and has no column in that of the entity"
            );
        }

        // A part has the type of a key, which every index takes.
        if (PartName.PartOf(member.Name) is not null && columns.ContainsKey(member.Name))
        {
            return null;
        }

        var property = members.FirstOrDefault(x => x.Name == member.Name);

        if (property is null)
        {
            return entity.References.Any(x => x.Name == member.Name)
                ? Unusable(entity, member, "it is a collection of entities, which has no column")
                : new DiagnosticInfo(
                    DiagnosticDescriptors.ConstraintUnknownMember,
                    member.Location,
                    new EquatableArray<string>([member.Name, entity.Name])
                );
        }

        return property.DslType == "JsonText" && !database.IsSqliteAlone()
            ? Unusable(entity, member, "PostgreSQL cannot order or compare a JsonText")
            : null;
    }

    // A member whose columns were all brought by earlier members adds none, and makes the column order ambiguous.
    private static DiagnosticInfo? AlreadyBrought(
        EntityModel entity,
        IndexMember member,
        IReadOnlyList<string> memberColumns,
        params Dictionary<string, string>[] held
    )
    {
        var holders = new List<string>();

        foreach (var column in memberColumns)
        {
            var holder = held.Select(x => x.TryGetValue(column, out var owner) ? owner : null)
                .FirstOrDefault(x => x is not null);

            if (holder is null)
            {
                return null;
            }

            if (!holders.Contains(holder))
            {
                holders.Add(holder);
            }
        }

        var subject = memberColumns.Count == 1 ? "its column is" : "its columns are";
        var by = string.Join(", ", holders.Select(x => $"'{x}'"));

        return Unusable(
            entity,
            member,
            $"{subject} already brought by {by}; leave '{member.Name}' out"
        );
    }

    private static void RecordColumns(
        IReadOnlyList<string> memberColumns,
        string member,
        Dictionary<string, string> target,
        Dictionary<string, string>? already = null
    )
    {
        foreach (var column in memberColumns)
        {
            if (already?.ContainsKey(column) == true || target.ContainsKey(column))
            {
                continue;
            }

            target[column] = member;
        }
    }

    private static IEnumerable<DiagnosticInfo> OptionProblems(
        EntityModel entity,
        IndexModel index,
        Dictionary<string, IReadOnlyList<string>> columns
    )
    {
        if (!index.IsPostgreSqlOnly)
        {
            if (index.Method is not null || index.Include.Count > 0)
            {
                yield return Refused(
                    index.Location,
                    "'using:' and 'include:' are of PostgreSQL alone; write "
                        + RuleNaming.Quoted(index.IsNamedAsRule, "postgres::index(…)")
                );
            }

            yield break;
        }

        var method = index.Method;

        if (method is not null && !IndexAccessMethod.Exists(method))
        {
            yield return Refused(
                index.Location,
                $"'{method}' is no access method; write one of \"{string.Join("\", \"", IndexAccessMethod.All)}\""
            );

            yield break;
        }

        if (method is not (null or "btree") && index.Members.Any(x => x.Descending))
        {
            yield return Refused(index.Location, $"a '{method}' index has no order, so no 'desc'");
        }

        if (
            method == "hash"
            && index
                .Members.SelectMany(x => x.IsExpression ? [x.Name] : columns[x.Name])
                .Distinct()
                .Count() > 1
        )
        {
            yield return Refused(index.Location, "a 'hash' index is over one column");
        }

        if (index.Include.Count > 0 && method is not (null or "btree" or "gist"))
        {
            yield return Refused(index.Location, $"a '{method}' index takes no 'include:'");
        }
    }

    private static DiagnosticInfo OfExternal(EntityModel entity, IndexModel index) =>
        new(
            DiagnosticDescriptors.IndexOnExternalEntity,
            index.Location,
            new EquatableArray<string>([entity.Name])
        );

    /// <summary><c>ORM508</c> of a member, with what is wrong with it.</summary>
    public static DiagnosticInfo Unusable(EntityModel entity, IndexMember member, string why) =>
        new(
            DiagnosticDescriptors.UnindexableMember,
            member.Location,
            new EquatableArray<string>([member.Name, entity.Name, why])
        );

    /// <summary><c>ORM510</c> for a <c>distinct_nulls: false</c> that changes nothing.</summary>
    public static DiagnosticInfo NullsOfNone(EntityModel entity, IndexModel index) =>
        Refused(
            index.Location,
            $"'distinct_nulls: false' changes nothing in an index of '{entity.Name}' whose members all have a value; "
                + "leave it out, or name an optional member"
        );

    private static DiagnosticInfo Refused(LocationInfo location, string why) =>
        new(DiagnosticDescriptors.InvalidIndexOption, location, new EquatableArray<string>([why]));
}
