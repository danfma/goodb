using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The SQL that one generated file asks for. In a project of several databases it is kept out of that file: an
/// abstract class has a member for each text, and each database implements it in a file of its own (095). With one
/// database there is no such class, and each text is written where it is used.
/// </summary>
internal sealed class SqlTexts(string typeName, TargetDatabase database)
{
    private const string DialectId = "global::Goodb.Abstractions.Providers.DialectId";
    private const string SharedPart = "Sql";

    private readonly List<Member> _members = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    /// <summary>The databases that the project says its schema runs on.</summary>
    public TargetDatabase Database => database;

    private IReadOnlyList<ISqlDialectRenderer> Renderers => DialectRenderers.Of(database);

    /// <summary>Whether the SQL of each database is in a file of its own.</summary>
    public bool AreApart => Renderers.Count > 1;

    /// <summary>The texts of the database that <paramref name="subject"/> gives, which refuses one without any.</summary>
    public string Of(string subject) => $"{typeName}.Of({subject})";

    /// <summary>Adds a text that is a constant of each database, and gives the member that has it.</summary>
    public string AddText(string unit, Func<ISqlDialectRenderer, string> render)
    {
        var name = Name(unit, "Sql");

        _members.Add(
            new Member(
                $"string {name} {{ get; }}",
                (writer, renderer) =>
                {
                    writer.Line($"public override string {name} =>");
                    writer.RawArg("    ", render(renderer), ";");
                }
            )
        );

        return name;
    }

    /// <summary>Adds a text that is composed of constants by which optional parameters have a value.</summary>
    /// <param name="unit">The name of the unit that runs it.</param>
    /// <param name="flags">The parameters, each a <c>bool</c>.</param>
    /// <param name="write">Writes the body of the method for one database.</param>
    public string AddComposed(
        string unit,
        IReadOnlyList<string> flags,
        Action<SourceWriter, ISqlDialectRenderer> write
    )
    {
        var name = Name(unit, "Sql");
        var signature = $"string {name}({string.Join(", ", flags.Select(x => "bool " + x))})";

        _members.Add(
            new Member(
                signature + ";",
                (writer, renderer) =>
                {
                    writer.Open("public override " + signature);
                    write(writer, renderer);
                    writer.Close();
                }
            )
        );

        return name;
    }

    /// <summary>Adds the order in which each database binds the values of a statement.</summary>
    public string AddOrder(string unit, Func<ISqlDialectRenderer, IEnumerable<int>> order)
    {
        const string span = "global::System.ReadOnlySpan<int>";
        var name = Name(unit, "Order");

        _members.Add(
            new Member(
                $"{span} {name} {{ get; }}",
                (writer, renderer) =>
                    writer.Line(
                        $"public override {span} {name} => [{string.Join(", ", order(renderer))}];"
                    )
            )
        );

        return name;
    }

    /// <summary>
    /// The files that go beside the one that asks for the texts, each with what its name ends in; none with one
    /// database, or without a text.
    /// </summary>
    public IEnumerable<(string Part, string Source)> Files(string @namespace)
    {
        if (!AreApart || _members.Count == 0)
        {
            yield break;
        }

        var shared = Start(@namespace).Open($"internal abstract class {typeName}");

        foreach (var member in _members)
        {
            shared.Line("public abstract " + member.Declaration);
        }

        shared
            .Line()
            .Line($"public static {typeName} Of({DialectId} dialect) => dialect switch")
            .Line("{");

        foreach (var renderer in Renderers)
        {
            shared.Line(
                $"    {DialectId}.{renderer.EnumMember} => {typeName}{renderer.EnumMember}.Instance,"
            );
        }

        shared.Line("    " + DialectSwitch.DefaultArm("dialect")).Line("};");

        yield return (SharedPart, shared.Close().ToString());

        foreach (var renderer in Renderers)
        {
            var type = typeName + renderer.EnumMember;

            var writer = Start(@namespace)
                .Open($"internal sealed class {type} : {typeName}")
                .Line($"internal static readonly {type} Instance = new();");

            foreach (var member in _members)
            {
                writer.Line();
                member.Write(writer, renderer);
            }

            yield return (renderer.EnumMember, writer.Close().ToString());
        }
    }

    /// <summary>What the names of the files that go beside another end in, whether they are written or not.</summary>
    public static IEnumerable<string> Parts =>
        DialectRenderers.All.Select(x => x.EnumMember).Prepend(SharedPart);

    private static SourceWriter Start(string @namespace) =>
        new SourceWriter()
            .Line("// <auto-generated/>")
            .Line("#nullable enable")
            .Line()
            .Line($"namespace {@namespace};")
            .Line();

    // Two groups may have a unit of one name, and one unit has several statements.
    private string Name(string unit, string suffix)
    {
        var name = unit + suffix;

        for (var i = 2; !_names.Add(name); i++)
        {
            name = unit + suffix + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return name;
    }

    private sealed record Member(
        string Declaration,
        Action<SourceWriter, ISqlDialectRenderer> Write
    );
}
