using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Emit;

/// <summary>The C# of one unit: its method, and the static members that the method reads rows with.</summary>
internal sealed record EmittedUnit(GroupName? Group, string Method, string? Helpers);

/// <summary>
/// Frames the units of one file: those outside a group go in an extension block of <c>ISession</c>, and those of a
/// group in a part of its struct. The method itself is the same in both.
/// </summary>
internal static class UnitWriter
{
    public const string SessionType = "global::Goodb.Abstractions.Sessions.ISession";

    /// <summary>
    /// The session in generated code. A unit names its parameters and <c>with</c> bindings freely, and they share the
    /// scope of the method, so this is not <c>session</c>.
    /// </summary>
    public const string SessionName = MethodScope.Session;

    public static void Write(
        SourceWriter writer,
        string className,
        IReadOnlyList<EmittedUnit> units
    )
    {
        var loose = units.Where(x => x.Group is null).ToList();

        if (loose.Count > 0)
        {
            writer
                .Open($"public static partial class {className}")
                // C# 14 extension block (FR-058): lets the generated surface grow to extension
                // properties/static members without a breaking shape change. The receiver is in
                // scope for every member, so the method bodies reference it directly.
                .Open($"extension({SessionType} {SessionName})");

            WriteBlocks(writer, loose.Select(x => x.Method));
            writer.Close(); // close the extension block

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
