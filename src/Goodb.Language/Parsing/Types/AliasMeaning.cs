using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>What a written type name means among the aliases of a module (035): one of the cases nested here.</summary>
internal abstract record AliasMeaning
{
    private AliasMeaning() { }

    /// <summary>It is no alias, and means what it says.</summary>
    public sealed record None : AliasMeaning;

    /// <summary>
    /// A broken alias, reported where it is declared and nowhere that uses it: who finds one records that what is read
    /// lacks it.
    /// </summary>
    public sealed record Broken : AliasMeaning;

    /// <summary>An alias of a collection.</summary>
    public sealed record OfCollection(string Alias, TypeReference Collection) : AliasMeaning;

    /// <summary>An alias of a type that is no collection.</summary>
    /// <param name="Alias">The name that was written.</param>
    /// <param name="Type">The type it names, through every other alias.</param>
    /// <param name="IsEntity">Whether that type is an entity of the module.</param>
    public sealed record OfType(string Alias, string Type, bool IsEntity) : AliasMeaning
    {
        /// <summary>The size that the alias says (079), or null.</summary>
        public TypeSize? Size { get; init; }
    }
}
