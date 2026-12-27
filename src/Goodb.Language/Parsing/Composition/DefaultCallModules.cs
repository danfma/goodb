namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>
/// Writes the call of each <c>@default</c> with the module of its function (072): the one where the default is written.
/// While members are composed every call names it; an entity that has a table then names another module alone, so that
/// renaming its own module changes nothing of the default.
/// </summary>
internal static class DefaultCallModules
{
    /// <summary>Names <paramref name="module"/> in each call that names none.</summary>
    public static void Name(EntityMembers members, string module)
    {
        for (var i = 0; i < members.Properties.Count; i++)
        {
            var property = members.Properties[i];

            if (property.Default is { Call: { Library: null, UsesColons: false } } value)
            {
                members.Properties[i] = property with { Default = value.Naming(module) };
            }
        }
    }

    /// <summary>The value as an entity of <paramref name="module"/> writes it.</summary>
    public static PropertyModel SeenFrom(PropertyModel property, string module) =>
        property.Default is { Call: { UsesColons: false } call } value && call.Library == module
            ? property with
            {
                Default = value.Naming(null),
            }
            : property;
}
