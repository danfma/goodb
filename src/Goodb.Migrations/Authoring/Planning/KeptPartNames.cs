using System.Linq;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// What is said of a reference that comes back to a key whose parts are not called as they were when it was kept: its
/// columns may hold the values of other parts, all of them present, so that no query for orphans finds them.
/// </summary>
internal static class KeptPartNames
{
    /// <summary>The comments above a <c>restore</c>; none when it has each part under the name it had.</summary>
    public static IReadOnlyList<string> WarningOf(KeptColumn kept)
    {
        if (!kept.HasOtherParts)
        {
            return [];
        }

        return
        [
            $"The key of {kept.Target!.Name} changed since {kept.Member} was kept. In 'run', give each column the value of "
                + "the part that it is named after:",
            .. kept.Parts.Select(Description).OfType<string>().Select(x => $"  {x}"),
        ];
    }

    private static string? Description(KeptPart part)
    {
        if (part.HasLeftTheKey)
        {
            return $"\"{part.Column}\" holds the part {part.Suffix}, which is gone.";
        }

        if (part.Renamed is not { } now)
        {
            return null;
        }

        return now.Suffix == part.Suffix
            ? $"\"{part.Column}\" holds the part {part.Suffix}, whose column is \"{now.Column}\" now."
            : $"\"{part.Column}\" holds the part that is called {now.Suffix} now.";
    }
}
