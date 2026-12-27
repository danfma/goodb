using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// The rules of a <c>struct</c> (048): what it declares, and where its name can stand. A <c>struct</c> says the members
/// of the items of a collection with a table, and nothing else.
/// </summary>
internal sealed class StructDeclaration(TokenStream tokens)
{
    // SQLite joins at most 64 tables, and a write joins one list for each member, and one for the key of a 'Map'.
    private const int MostMembers = 63;

    /// <summary>
    /// The <c>struct</c> of the members that were read, without those that one cannot declare, each of which is
    /// reported.
    /// </summary>
    public StructModel Declare(string name, LocationInfo location, EntityMembers members)
    {
        var values = new List<PropertyModel>();

        // A member of this type would be the value, and an item of a collection of it the struct.
        if (TypeMap.TryMap(name, out _))
        {
            Invalid(location, $"'{name}' is the name of a value type");
        }

        foreach (var property in members.Properties)
        {
            if (Refused(property) is { } said)
            {
                Invalid(property.NameLocation ?? location, $"'{property.Name}' of '{name}' {said}");
            }
            else
            {
                values.Add(property);
            }
        }

        foreach (var reference in members.References)
        {
            Invalid(
                reference.NameLocation ?? location,
                $"'{reference.Name}' of '{name}' is no value; a struct has values only"
            );
        }

        // '@index' and '@unique(where:)' after a member (063).
        foreach (var index in members.Indexes)
        {
            Invalid(
                index.Location,
                $"'{index.Members[0].Name}' of '{name}' takes no index: only an entity declares those of its table"
            );
        }

        foreach (var collection in members.Collections)
        {
            Invalid(
                collection.NameLocation,
                $"'{collection.Name}' of '{name}' is a collection; a struct has values only"
            );
        }

        if (members.Constraints.Count > 0)
        {
            Invalid(location, $"'{name}' has no key and no constraint over several members");
        }

        if (members.Properties.Count + members.References.Count + members.Collections.Count == 0)
        {
            Invalid(location, $"'{name}' declares no member");
        }

        if (values.Count > MostMembers)
        {
            Invalid(location, $"'{name}' has more than {MostMembers} members");
        }

        return new StructModel(name, new EquatableArray<PropertyModel>([.. values]), location);
    }

    /// <summary>Reports the annotations in front of a <c>struct</c>, or after its name: it takes none.</summary>
    public void RefuseAnnotations(string name, IReadOnlyList<Annotation> annotations)
    {
        foreach (var annotation in annotations)
        {
            Invalid(
                annotation.Location,
                $"'{name}' is a struct, which takes no annotation of its own"
            );
        }
    }

    /// <summary>
    /// Gives each collection whose element is a <c>struct</c> the members of it, and refuses the uses of one that
    /// nothing can hold. A collection that is refused is left out, as a member that names a <c>struct</c> is.
    /// </summary>
    public void Attach(List<EntityModel> entities, IReadOnlyList<StructModel> structs)
    {
        if (structs.Count == 0)
        {
            return;
        }

        var declared = structs.GroupBy(x => x.Name).ToDictionary(x => x.Key, x => x.First());

        foreach (var again in structs.Where(x => declared[x.Name] != x))
        {
            Invalid(again.Location, $"'{again.Name}' is declared more than once");
        }

        foreach (var taken in structs.Where(x => entities.Any(e => e.Name == x.Name)))
        {
            Invalid(taken.Location, $"'{taken.Name}' is the name of an entity too");
        }

        for (var i = 0; i < entities.Count; i++)
        {
            entities[i] = Attached(entities[i], declared);
        }
    }

    private EntityModel Attached(EntityModel entity, Dictionary<string, StructModel> structs)
    {
        var references = entity.References.Where(x => !IsMisused(x, structs)).ToList();

        // One that is inherited from another file has the struct of that file, whatever this one declares.
        var collections = entity
            .Collections.Select(x =>
                x.Struct is null && structs.TryGetValue(x.Element, out var element)
                    ? Holding(entity.Name, x, element)
                    : x
            )
            .OfType<TableCollectionModel>()
            .ToList();

        return entity with
        {
            References = new EquatableArray<ReferenceModel>([.. references]),
            Collections = new EquatableArray<TableCollectionModel>([.. collections]),
        };
    }

    private bool IsMisused(ReferenceModel reference, Dictionary<string, StructModel> structs)
    {
        if (!structs.ContainsKey(reference.TargetEntity))
        {
            return false;
        }

        Misused(
            reference.TargetLocation,
            $"'{reference.TargetEntity}' is a struct, which only a collection with 'table:' holds"
        );

        return true;
    }

    /// <summary>
    /// The collection with the <c>struct</c> of its elements, or null after reporting why it cannot hold it.
    /// </summary>
    /// <param name="owner">The name of the entity that declares the collection.</param>
    /// <param name="collection">The collection.</param>
    /// <param name="element">The <c>struct</c> of its elements.</param>
    public TableCollectionModel? Holding(
        string owner,
        TableCollectionModel collection,
        StructModel element
    )
    {
        if (collection.Kind == ReferenceKind.Set)
        {
            Misused(
                collection.ElementLocation,
                $"'{collection.Name}' is a Set of a struct, whose every member would have to be in its key; declare a List"
            );

            return null;
        }

        if (collection.Table.Value is not null)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidCollectionTableOption,
                collection.Table.Location,
                $"'value' names one column, and the members of '{element.Name}' name their own"
            );
        }

        var held = collection with { Struct = element };

        // The columns beside those of the members are named as members are.
        string[] taken =
        [
            CollectionTables.BackReferenceName(owner),
            CollectionTables.KeyMemberOf(collection),
        ];

        foreach (var member in element.Members.Where(x => taken.Contains(x.Name)))
        {
            Invalid(
                member.NameLocation ?? element.Location,
                $"'{member.Name}' of '{element.Name}' has the name of a column of '{collection.Name}'; "
                    + "name the member otherwise, and its column with '@column'"
            );
        }

        return element.Members.Any(x => taken.Contains(x.Name)) || element.Members.Count == 0
            ? null
            : held;
    }

    // What one value of a struct cannot be.
    private static string? Refused(PropertyModel property) =>
        property switch
        {
            { IsValueCollection: true } => "is a collection; a struct has values only",
            { IsGenerated: true } => "cannot be '@generated': nothing fills an item",
            { IsConcurrency: true } => "cannot be '@concurrency': an item has no version",
            { Default: not null } => "cannot have a '@default': an item is written whole",
            { IsPrimary: true } => "cannot be '@primary': an item has no key of its own",
            _ when property.Constraints.Any(x =>
                    x.Kind is ConstraintKind.Primary or ConstraintKind.Unique
                ) => "takes no '@primary' or '@unique': an item has no key of its own",
            _ => null,
        };

    private void Invalid(LocationInfo location, string said) =>
        tokens.Report(DiagnosticDescriptors.InvalidStruct, location, said);

    private void Misused(LocationInfo location, string said) =>
        tokens.Report(DiagnosticDescriptors.MisusedStruct, location, said);
}
