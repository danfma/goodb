using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>The C# of one unit: its method, and the static members that the method reads rows with.</summary>
/// <param name="Group">The group that holds the unit, or null.</param>
/// <param name="Method">The method of the unit.</param>
/// <param name="Helpers">The static members that the method reads rows with, or null.</param>
internal sealed record EmittedUnit(GroupName? Group, string Method, string? Helpers);

/// <summary>
/// Frames the units of one file: those outside a group go in extension blocks of <c>ISession</c>, and those of a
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
        IReadOnlyList<EmittedUnit> units,
        TypeAccessibility accessibility
    )
    {
        var loose = units.Where(x => x.Group is null).ToList();

        if (loose.Count > 0)
        {
            writer
                .Open($"{accessibility.Keyword()} static partial class {className}")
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
            writer.Open($"{accessibility.Keyword()} readonly partial struct {group.Key.TypeName}");
            WriteBlocks(writer, group.Select(x => x.Method));
            WriteBlocks(writer, group.Select(x => x.Helpers));
            writer.Close().Line();
        }
    }

    /// <summary>Writes the records of the results, with the accessibility of the project.</summary>
    public static void WriteRecords(
        SourceWriter writer,
        IEnumerable<RecordDeclaration> records,
        TypeAccessibility accessibility
    )
    {
        foreach (var record in records)
        {
            writer.Line($"{accessibility.Keyword()} {record.Text}");
        }
    }

    /// <summary>
    /// Declares the session as a local in a method of a group that reads it from a local function, which a struct
    /// does not let read the value it was built with.
    /// </summary>
    public static void WriteGroupSession(
        SourceWriter writer,
        GroupName? group,
        bool isReadByLocalFunction
    )
    {
        if (group is not null && isReadByLocalFunction)
        {
            writer.Line($"var {SessionName} = this.Session;");
        }
    }

    /// <summary>
    /// Refuses, before any statement runs, a session of a database that the project does not run on (077), and one
    /// of a database that has no name for a function of the unit (042).
    /// </summary>
    public static void WriteUnavailable(
        SourceWriter writer,
        IReadOnlyList<UnavailableOn> unavailable
    )
    {
        if (writer.Database.IsPostgreSqlAlone())
        {
            WriteRefusal(
                writer,
                "!=",
                PostgreSqlRenderer.Instance.EnumMember,
                "Goodb: this unit is of a schema that runs on PostgreSQL alone (GoodbDatabase)."
            );
        }

        foreach (var (database, function) in unavailable)
        {
            var renderer = writer.Renderers.FirstOrDefault(x => x.Database == database);

            if (renderer is not null)
            {
                WriteRefusal(
                    writer,
                    "==",
                    renderer.EnumMember,
                    $"Goodb: function '{function}' has no name for {database.Value}."
                );
            }
        }
    }

    /// <summary>
    /// Refuses, before any statement runs, a session of a database that has no row lock for a unit that locks rows
    /// (059).
    /// </summary>
    public static void WriteRowLockRefusal(SourceWriter writer, string unit, string rowLock)
    {
        foreach (var renderer in writer.Renderers.Where(x => !x.LocksRows))
        {
            WriteRefusal(
                writer,
                "==",
                renderer.EnumMember,
                $"Goodb: query '{unit}' locks rows ('{rowLock}'), which {renderer.Database.Value} does not do."
            );
        }
    }

    /// <summary>
    /// Refuses, before any statement runs, a session of a database that has no row lock for a mutation that uses
    /// <c>skip locked</c>.
    /// </summary>
    public static void WriteSkipLockedRefusal(SourceWriter writer, string unit)
    {
        foreach (var renderer in writer.Renderers.Where(x => !x.LocksRows))
        {
            WriteRefusal(
                writer,
                "==",
                renderer.EnumMember,
                $"Goodb: mutation '{unit}' uses 'skip locked', which {renderer.Database.Value} does not do."
            );
        }
    }

    /// <summary>Refuses negative row-count parameters before anything is sent.</summary>
    public static void WriteNonNegative(
        SourceWriter writer,
        IReadOnlyList<QueryParameter> nonNegative
    )
    {
        foreach (var bounded in nonNegative)
        {
            var name = MethodScope.Identifier(bounded.Name);
            var value = bounded.IsOptional ? name + ".GetValueOrDefault()" : name;

            writer.Line(
                $"global::System.ArgumentOutOfRangeException.ThrowIfNegative({value}, {SymbolDisplay.FormatLiteral(bounded.Name, quote: true)});"
            );
        }
    }

    private static void WriteRefusal(
        SourceWriter writer,
        string comparison,
        string dialect,
        string message
    ) =>
        writer
            .Open(
                $"if ({SessionName}.Dialect {comparison} global::Goodb.Abstractions.Providers.DialectId.{dialect})"
            )
            .Line(
                $"throw new global::System.NotSupportedException({SymbolDisplay.FormatLiteral(message, quote: true)});"
            )
            .Close();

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
