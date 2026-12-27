using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a database could not create of the indexes of an entity (063).</summary>
internal static class IndexRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention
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
            diagnostics.AddRange(MemberProblems(entity, index, members, columns));

            // What is said of the options would be said of members that cannot be there.
            if (diagnostics.Count == before)
            {
                diagnostics.AddRange(OptionProblems(entity, index, columns));
            }

            if (index.Where is not null)
            {
                CheckDefinition.ConditionOfIndex(
                    index,
                    entity.Name,
                    members,
                    convention,
                    diagnostics
                );
            }
        }

        return diagnostics;
    }

    private static IEnumerable<DiagnosticInfo> MemberProblems(
        EntityModel entity,
        IndexModel index,
        IReadOnlyList<PropertyModel> members,
        Dictionary<string, IReadOnlyList<string>> columns
    )
    {
        var held = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var member in index.Members.Concat(index.Include))
        {
            var property = members.FirstOrDefault(x => x.Name == member.Name);

            if (entity.Collections.Any(x => x.Name == member.Name))
            {
                yield return Unusable(
                    entity,
                    member,
                    "it is a collection with a table of its own, and has no column in that of the entity"
                );

                continue;
            }

            if (property is null)
            {
                yield return entity.References.Any(x => x.Name == member.Name)
                    ? Unusable(
                        entity,
                        member,
                        "it is a collection of entities, which has no column"
                    )
                    : new DiagnosticInfo(
                        DiagnosticDescriptors.ConstraintUnknownMember,
                        member.Location,
                        new EquatableArray<string>([member.Name, entity.Name])
                    );

                continue;
            }

            if (property.DslType == "JsonText")
            {
                yield return Unusable(
                    entity,
                    member,
                    "PostgreSQL cannot order or compare a JsonText"
                );

                continue;
            }

            // A member that is named twice, or a column that two members hold.
            if (columns[member.Name].Any(x => !held.Add(x)))
            {
                if (index.Include.Contains(member) && index.Members.Any(x => x.Name == member.Name))
                {
                    yield return Refused(
                        member.Location,
                        $"'{member.Name}' of '{entity.Name}' is in the key of the index, so 'include:' does not take it"
                    );
                }
                else
                {
                    yield return Unusable(
                        entity,
                        member,
                        "it is named twice, or holds a column that another member of the index holds"
                    );
                }
            }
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
                    "'using:' and 'include:' are of PostgreSQL alone; write '@postgres::index(…)'"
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

        if (method == "hash" && index.Members.Sum(x => columns[x.Name].Count) > 1)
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

    private static DiagnosticInfo Unusable(EntityModel entity, IndexMember member, string why) =>
        new(
            DiagnosticDescriptors.UnindexableMember,
            member.Location,
            new EquatableArray<string>([member.Name, entity.Name, why])
        );

    private static DiagnosticInfo Refused(LocationInfo location, string why) =>
        new(DiagnosticDescriptors.InvalidIndexOption, location, new EquatableArray<string>([why]));
}
