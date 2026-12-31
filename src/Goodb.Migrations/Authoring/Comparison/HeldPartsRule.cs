using Goodb.SourceGeneration;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>What two keys, or two indexes, have to agree on of the parts that their columns hold (040, 096).</summary>
internal static class HeldPartsRule
{
    /// <summary>
    /// Whether the two hold the same parts, where one of them names a part. A reference that starts or stops sharing, or
    /// whose target has another key, has other columns under its name: what names parts does not follow it, as what names
    /// it whole does.
    /// </summary>
    public static bool IsMetBy(
        EquatableArray<string> held,
        EquatableArray<string> others,
        bool isPartNamed
    ) => !isPartNamed || held.Equals(others);
}
