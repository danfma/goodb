using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>What a part of a key of several is called.</summary>
/// <param name="Column">Its column, in the table of the key.</param>
/// <param name="Suffix">What names it in the column of a reference: its member, whatever <c>@column</c> says.</param>
internal readonly record struct KeyPartName(string Column, string Suffix);

/// <summary>
/// A member that a part of a key is read through, by the <see cref="ReplayedEntity.Id"/> of its entity. Its name is empty
/// once it is dropped, so that no other one is taken for it.
/// </summary>
internal readonly record struct KeyMember(int Entity, string Member);

/// <summary>
/// The parts of the keys of several columns, each by the members that it is read through. Those say that a part is the
/// same one while its names change, also when two parts have one name for a moment.
/// </summary>
internal static class KeyParts
{
    /// <summary>What the parts of the keys of an entity are called now; none while it has no key that can be held.</summary>
    public static IReadOnlyDictionary<EquatableArray<KeyMember>, KeyPartName> NamesOf(
        ReplayedEntity entity,
        IReferenceBindings references,
        NamingConvention convention
    )
    {
        var resolution = new KeyResolution<ReplayedEntity>(
            x => x.Model,
            (owner, reference) => references.TargetOf(owner, reference.Name),
            convention
        );

        var names = new Dictionary<EquatableArray<KeyMember>, KeyPartName>();

        Add(resolution.KeyOf(entity));

        foreach (var unique in UniqueKeys.UniquesOf(entity.Model))
        {
            var uniqueKey = resolution.KeyOfMembers(entity, unique);

            if (uniqueKey.IsComposite)
            {
                Add(uniqueKey);
            }
        }

        return names;

        void Add(EntityKey key)
        {
            foreach (var column in key.Columns)
            {
                names[PathOf(entity, column.Path, references)] = new KeyPartName(
                    column.Column,
                    column.Suffix(convention)
                );
            }
        }
    }

    /// <summary>The members named by <paramref name="path"/>, from <paramref name="entity"/> on.</summary>
    public static EquatableArray<KeyMember> PathOf(
        ReplayedEntity entity,
        IEnumerable<string> path,
        IReferenceBindings references
    )
    {
        var members = new List<KeyMember>();
        var owner = entity;

        foreach (var name in path)
        {
            members.Add(new KeyMember(owner.Id, name));
            owner = references.TargetOf(owner, name) ?? owner;
        }

        return new EquatableArray<KeyMember>([.. members]);
    }
}
