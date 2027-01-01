using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>What one entity declares, before and after what it extends is composed into it.</summary>
internal sealed class EntityMembers
{
    /// <summary>The words that declare them, for the texts that say where something is written.</summary>
    public string Declaration { get; init; } = string.Empty;

    /// <summary>Whether these members belong to a <c>record</c> rather than an entity or trait.</summary>
    public bool IsRecord { get; init; }

    public List<PropertyModel> Properties { get; } = [];

    public List<ReferenceModel> References { get; } = [];

    public List<ConstraintModel> Constraints { get; } = [];

    public List<PolicyModel> Policies { get; } = [];

    /// <summary>The collections with a table of their own (048).</summary>
    public List<TableCollectionModel> Collections { get; } = [];

    public List<IndexModel> Indexes { get; } = [];

    /// <summary>What it reads of the session by the bases of other modules (041).</summary>
    public List<InheritedSessionReads> InheritedSessionReads { get; } = [];

    /// <summary>The reports of its old forms, which wait for the entity to be whole.</summary>
    public List<System.Action<System.Func<ConstraintModel, bool>>> Reports { get; } = [];

    /// <summary>Whether something that it extends does not bring all of its members (035).</summary>
    public bool LacksInheritedMembers { get; init; }

    /// <summary>Marks what a trait declares itself, before what it extends is composed into it.</summary>
    public void DeclaredByTrait(string trait)
    {
        Mark(Properties, x => x with { Trait = trait });
        Mark(References, x => x with { Trait = trait });
        Mark(Collections, x => x with { Trait = trait });
        Mark(Constraints, x => x with { Trait = trait });
        Mark(Policies, x => x with { Trait = trait });
        Mark(Indexes, x => x with { Trait = trait });
    }

    private static void Mark<T>(List<T> declared, System.Func<T, T> marked)
    {
        for (var i = 0; i < declared.Count; i++)
        {
            declared[i] = marked(declared[i]);
        }
    }

    public static EntityMembers Of(EntityModel entity)
    {
        var members = new EntityMembers();
        members.Properties.AddRange(entity.Properties);
        members.References.AddRange(entity.References);
        members.Collections.AddRange(entity.Collections);
        members.Constraints.AddRange(entity.Constraints);
        members.Policies.AddRange(entity.Policies);
        members.Indexes.AddRange(entity.Indexes);

        return members;
    }
}
