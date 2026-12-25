using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What to declare instead of a reference to an entity with a composite key: a value member for each column of the
/// key, followed through the parts that refer to other entities.
/// </summary>
internal static class ReferenceKeyAdvice
{
    // Each entity whose key refers to two others doubles the values: past this there is nothing anyone would write.
    private const int MaxValues = 32;

    public static string For(
        ReferenceModel reference,
        EntityModel target,
        IReadOnlyList<EntityModel> entities
    )
    {
        // One more than the limit tells that the key is over it, without walking the rest.
        var parts = Parts(reference.Name, target, entities, ImmutableList.Create(target.Name))
            .Take(MaxValues + 1)
            .ToList();

        if (parts.Count > MaxValues)
        {
            return $"no value member can be suggested, since the key comes to more than {MaxValues} values";
        }

        var optional = reference.IsRequired ? string.Empty : "?";

        var values = string.Join(
            " ",
            parts.OfType<KeyValue>().Select(x => $"{x.Name}: {x.DslType}{optional};")
        );

        var gaps = parts.OfType<KeyGap>().ToList();
        var reasons = string.Join(" and ", gaps.Select(x => $"for '{x.Name}', since {x.Reason}"));

        if (gaps.Count == 0)
        {
            return $"declare them here as value members, such as '{values}'";
        }

        return values.Length == 0
            ? $"no value member can be suggested {reasons}"
            : $"declare them here as value members, such as '{values}', with no declaration {reasons}";
    }

    // 'path' holds the entities followed to reach 'entity', itself included.
    private static IEnumerable<KeyPart> Parts(
        string prefix,
        EntityModel entity,
        IReadOnlyList<EntityModel> entities,
        ImmutableList<string> path
    )
    {
        var key = EntityColumns.KeyMemberNames(entity);

        foreach (var member in key)
        {
            // A key of one member is the reference itself, so it adds nothing to the name.
            var name = key.Count == 1 ? prefix : $"{prefix}_{member}";

            if (entity.Properties.FirstOrDefault(x => x.Name == member) is { } property)
            {
                yield return new KeyValue(name, property.DslType);
            }
            else if (
                EntityColumns.ToOne(entity).FirstOrDefault(x => x.Name == member) is { } reference
            )
            {
                foreach (var part in Followed(name, reference.TargetEntity, entities, path))
                {
                    yield return part;
                }
            }
        }
    }

    private static IEnumerable<KeyPart> Followed(
        string name,
        string targetName,
        IReadOnlyList<EntityModel> entities,
        ImmutableList<string> path
    )
    {
        var target = entities.FirstOrDefault(x => !x.IsAbstract && x.Name == targetName);

        if (target is null)
        {
            return [new KeyGap(name, $"'{targetName}' is no entity with a table")];
        }

        if (path.Contains(target.Name))
        {
            return [new KeyGap(name, $"the key of '{target.Name}' leads back to itself")];
        }

        if (EntityColumns.KeyMemberNames(target).Count == 0)
        {
            return [new KeyGap(name, $"'{target.Name}' has no primary key")];
        }

        // A longer path is not followed, so that no schema can take the recursion past the stack.
        return path.Count == MaxValues
            ? [new KeyGap(name, $"its key goes through more than {MaxValues} entities")]
            : Parts(name, target, entities, path.Add(target.Name));
    }

    private abstract record KeyPart(string Name);

    private sealed record KeyValue(string Name, string DslType) : KeyPart(Name);

    private sealed record KeyGap(string Name, string Reason) : KeyPart(Name);
}
