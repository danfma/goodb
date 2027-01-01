using System.Collections.Concurrent;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>
/// What may be named where a type stands, which a completion offers. The validators of the collections of values take
/// their value types from here; that an entity or a collection may be written is in the parsers themselves.
/// </summary>
/// <param name="Values">The value types.</param>
internal sealed record AcceptedTypes(IEnumerable<string> Values)
{
    // One for each place, made once: a build asks too.
    private static readonly ConcurrentDictionary<TypePlace, AcceptedTypes> ByPlace = new();

    /// <summary>Whether a scalar may be named.</summary>
    public bool TakesScalars { get; init; }

    /// <summary>Whether a scalar of any file of the module may be named, as a parameter of a unit is typed (045).</summary>
    public bool TakesScalarsOfUnits { get; init; }

    /// <summary>Whether an entity may be named.</summary>
    public bool TakesEntities { get; init; }

    /// <summary>Whether a collection may be written.</summary>
    public bool TakesCollections { get; init; }

    public static AcceptedTypes At(TypePlace place) => ByPlace.GetOrAdd(place, Of);

    private static AcceptedTypes Of(TypePlace place) =>
        place switch
        {
            TypePlace.Member or TypePlace.AliasType => new AcceptedTypes(TypeMap.Names)
            {
                TakesScalars = true,
                TakesEntities = true,
                TakesCollections = true,
            },
            TypePlace.MemberElement or TypePlace.AliasElement => new AcceptedTypes(
                ValueCollectionType.ElementTypes
            )
            {
                TakesScalars = true,
                TakesEntities = true,
            },
            TypePlace.MemberKey or TypePlace.AliasKey => new AcceptedTypes(
                ValueCollectionType.KeyTypes
            )
            {
                TakesScalars = true,
            },
            // A member of the entities, so not the types that a collection of values is keyed by.
            TypePlace.EntityMapKey => new AcceptedTypes(
                TypeMap.Names.Where(CollectionRules.CanBeKey)
            )
            {
                TakesScalars = true,
            },
            TypePlace.Parameter => new AcceptedTypes(TypeMap.Names)
            {
                TakesScalarsOfUnits = true,
                TakesEntities = true,
                TakesCollections = true,
            },
            TypePlace.ParameterElement or TypePlace.FunctionElement => new AcceptedTypes(
                ValueCollectionType.ElementTypes
            ),
            TypePlace.ParameterKey or TypePlace.FunctionKey => new AcceptedTypes(
                ValueCollectionType.KeyTypes
            ),
            TypePlace.FunctionParameter => new AcceptedTypes(TypeMap.Names)
            {
                TakesCollections = true,
            },
            TypePlace.SessionValue => new AcceptedTypes(SessionResolution.Types)
            {
                TakesScalars = true,
            },
            TypePlace.Extension => new AcceptedTypes(TypeMap.Names)
            {
                TakesScalars = true,
                TakesEntities = true,
            },
            TypePlace.ListElement => new AcceptedTypes(TypeMap.Names)
            {
                TakesScalarsOfUnits = true,
            },
            _ => new AcceptedTypes(TypeMap.Names),
        };
}
