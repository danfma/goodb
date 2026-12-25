using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Emit;

/// <summary>The C# of one unit: its method, and the static members that the method reads rows with.</summary>
/// <param name="Group">The group that holds the unit, or null.</param>
/// <param name="Receiver">The name the session has in the method (see <see cref="Naming.SessionReceiver"/>).</param>
/// <param name="Method">The method of the unit.</param>
/// <param name="Helpers">The static members that the method reads rows with, or null.</param>
internal sealed record EmittedUnit(
    GroupName? Group,
    string Receiver,
    string Method,
    string? Helpers
);

/// <summary>
/// Frames the units of one file: those outside a group go in extension blocks of <c>ISession</c>, and those of a
/// group in a part of its struct. The method itself is the same in both.
/// </summary>
internal static class UnitWriter
{
    public const string SessionType = "global::Goodb.Abstractions.Sessions.ISession";

    public static void Write(
        SourceWriter writer,
        string className,
        IReadOnlyList<EmittedUnit> units
    )
    {
        var loose = units.Where(x => x.Group is null).ToList();

        if (loose.Count > 0)
        {
            writer.Open($"public static partial class {className}");
            // C# 14 extension blocks (FR-058): let the generated surface grow to extension properties/static
            // members without a breaking shape change. The receiver is in scope for every member.
            ExtensionBlocks.Write(writer, loose.Select(x => (x.Receiver, x.Method)));

            // Collection readers (018) are plain static methods on the query class — in
            // scope for the materializer lambdas, but outside the extension block.
            WriteBlocks(writer, loose.Select(x => x.Helpers));
            writer.Close().Line();
        }

        foreach (var group in units.Where(x => x.Group is not null).GroupBy(x => x.Group!.Value))
        {
            writer.Open($"public readonly partial struct {group.Key.TypeName}");
            WriteBlocks(writer, group.Select(x => x.Method));
            WriteBlocks(writer, group.Select(x => x.Helpers));
            writer.Close().Line();
        }
    }

    /// <summary>
    /// Declares <paramref name="receiver"/> in a method of a group, where the session is what the struct was built
    /// with: under another name when a parameter took <c>session</c>, or as a local when a local function reads it,
    /// which a struct does not let it do with that value.
    /// </summary>
    public static void WriteGroupSession(
        SourceWriter writer,
        GroupName? group,
        string receiver,
        bool isReadByLocalFunction
    )
    {
        if (group is not null && (receiver != "session" || isReadByLocalFunction))
        {
            writer.Line($"var {receiver} = Session;");
        }
    }

    private static void WriteBlocks(SourceWriter writer, IEnumerable<string?> blocks)
    {
        foreach (var block in blocks.Where(x => x is not null))
        {
            foreach (var line in block!.Split('\n'))
            {
                writer.Line(line);
            }
        }
    }
}
