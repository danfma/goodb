namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>Where annotations are read that stand for rules of an entity, outside a <c>rules</c> block (085).</summary>
internal enum OldRuleSite
{
    /// <summary>Nowhere of these: an annotation is written with its <c>@</c>.</summary>
    None,

    /// <summary>In front of an entity or after its name: the rule goes in the <c>rules</c> block.</summary>
    Declaration,

    /// <summary>In a change of an entity, which has no <c>rules</c> block.</summary>
    Change,
}
