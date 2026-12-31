using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a collection with a table needs of the entities around it (048): an element that is no entity, and an owner
/// whose key its rows can hold.
/// </summary>
internal static class CollectionTableRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<EntityModel> entities,
        System.Func<string, bool> isEntity,
        System.Func<string, bool> isRecord,
        System.Func<string, bool> isView
    ) =>
        // One that a trait or an abstract entity declares is in every entity that extends it, and is reported once.
        entities
            .SelectMany(x => x.Collections, (owner, collection) => (Owner: owner, collection))
            .SelectMany(x => ProblemsOf(x.Owner, x.collection, isEntity, isRecord, isView))
            .Distinct();

    private static IEnumerable<DiagnosticInfo> ProblemsOf(
        EntityModel owner,
        TableCollectionModel collection,
        System.Func<string, bool> isEntity,
        System.Func<string, bool> isRecord,
        System.Func<string, bool> isView
    )
    {
        if (
            collection.Record is null
            && !ValueCollectionType.ElementTypes.Contains(collection.Element)
        )
        {
            yield return NoElement(collection, isEntity, isRecord, isView);
        }

        if (owner.IsTemplate)
        {
            yield break;
        }

        // Goodb creates nothing for an external entity (049), and a collection with a table is a table that Goodb makes,
        // empties with its owner and keeps the policies of.
        if (owner.IsExternal)
        {
            yield return Refused(
                DiagnosticDescriptors.InvalidCollectionTableOption,
                collection.Table.Location,
                $"'{owner.Name}' is external, for which nothing is created; declare the table of '{collection.Name}' "
                    + "as an 'external entity' of its own"
            );
        }

        // An item is reached where the row of its owner is seen, which is asked under the policies for 'select' whatever is
        // done with the item. A role that may only read the owners would write their items (069).
        if (owner.Policies.FirstOrDefault(x => x.Command is not null) is { Command: { } command })
        {
            yield return Refused(
                DiagnosticDescriptors.CollectionTableUnderPolicyOfCommand,
                collection.Table.Location,
                collection.Name,
                owner.Name,
                PolicyCommandWords.WordOf(command)
            );
        }

        if (CollectionTables.RepeatedMember(owner, collection) is { } repeated)
        {
            yield return Refused(
                DiagnosticDescriptors.RepeatedCollectionTableMember,
                collection.NameLocation,
                collection.Name,
                owner.Name,
                repeated
            );
        }

        var key = EntityColumns.KeyMemberNames(owner);

        if (key.Count == 0)
        {
            yield return Refused(
                DiagnosticDescriptors.CollectionTableOwnerWithoutKey,
                collection.NameLocation,
                collection.Name,
                owner.Name
            );
        }
        else if (EntityColumns.HasCompositeKey(owner) && collection.Table.Owner is not null)
        {
            yield return Refused(
                DiagnosticDescriptors.InvalidCollectionTableOption,
                collection.Table.Location,
                $"'owner' names one column, and the key of '{owner.Name}' is several"
            );
        }
    }

    // Why what is no value type and no record of the file cannot be an element. An entity of the name is meant before a
    // record of another file, as the module of the writer is where a name is looked for first.
    private static DiagnosticInfo NoElement(
        TableCollectionModel collection,
        System.Func<string, bool> isEntity,
        System.Func<string, bool> isRecord,
        System.Func<string, bool> isView
    )
    {
        if (isEntity(collection.Element))
        {
            return Refused(
                DiagnosticDescriptors.EntityInCollectionTable,
                collection.ElementLocation,
                collection.Element
            );
        }

        if (isView(collection.Element))
        {
            return ViewTargets.Refused(collection);
        }

        // A record of the module is already on the collection, so one that is found by its name is of another.
        return isRecord(collection.Element)
            ? Refused(
                DiagnosticDescriptors.MisusedRecord,
                collection.ElementLocation,
                $"'{collection.Element}' is a record of another module; a collection holds those of its own"
            )
            : Refused(
                DiagnosticDescriptors.UndefinedLinkTarget,
                collection.ElementLocation,
                collection.Name,
                collection.Element
            );
    }

    private static DiagnosticInfo Refused(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] said
    ) => new(descriptor, location, new EquatableArray<string>(said));
}
