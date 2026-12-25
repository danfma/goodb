using System;
using System.Linq;

namespace Goodb.Language.Tests.Replay;

// Statements over so few names that most of them meet what an earlier one did: taken, kept, dropped or not there.
internal sealed class RandomMigrations(int seed)
{
    private static readonly string[] Modules = ["m", "n"];
    private static readonly string[] Entities = ["A", "B", "C"];
    private static readonly string[] Members = ["id", "a", "b", "c"];
    private static readonly string[] Names = ["x", "y", "a", "a_id"];

    private static readonly string[] Types =
    [
        "Int",
        "Long",
        "String",
        "Uuid",
        "Bool",
        "DateTime",
        "Json",
        "Nothing",
        "A",
        "B",
        "C",
        "m.A",
        "n.B",
    ];

    private readonly Random _random = new(seed);

    public string Migration() =>
        string.Join(
            "\n",
            Enumerable.Range(0, 1 + Math.Max(0, _random.Next(6) - 3)).Select(_ => Statement())
        );

    private string Statement() =>
        _random.Next(16) switch
        {
            0 => $"module {One(Modules)};",
            1 => $"create {Schema()}module {One(Modules)};",
            2 =>
                $"alter {Schema()}module {One(Modules)}{(Seldom() ? " { remove @schema; }" : ";")}",
            3 => $"rename module {One(Modules)} to {One(Modules)};",
            4 => $"{Removal()} module {One(Modules)};",
            5 or 6 or 7 => Create(),
            8 => $"rename entity {Entity()} to {Entity()};",
            9 => $"{Removal()} entity {Entity()};",
            10 => Seldom() ? $"declare {{ {Create()} }} run {{ sql {{ SELECT 1 }} }}" : "todo;",
            _ => $"alter {Table()}entity {Entity()} {{ {Changes()} }}",
        };

    private string Create() =>
        $"create {Table()}{(Seldom() ? $"@unique({One(Members)}, {One(Members)}) " : "")}"
        + $"entity {Entity()} {{ {(Seldom() ? "" : "@primary id: Int; ")}"
        + string.Join(" ", Enumerable.Range(0, _random.Next(4)).Select(_ => Member()))
        + " }";

    private string Changes() =>
        string.Join(
            " ",
            Enumerable.Range(0, 1 + Math.Max(0, _random.Next(5) - 2)).Select(_ => Change())
        );

    private string Change() =>
        _random.Next(14) switch
        {
            0 or 1 => $"add {Member()}",
            2 => $"alter {Member()}",
            3 => $"restore {Member()}",
            4 => $"rename {One(Members)} to {One(Members)};",
            5 => $"keep {One(Members)};",
            6 => $"drop {One(Members)};",
            7 => $"add @{(Seldom() ? "primary" : "unique")}({One(Members)}, {One(Members)});",
            8 => $"add @check({One(Members)} > 0, name: \"{One(Names)}\");",
            9 => $"remove @{(Seldom() ? "primary" : "unique")}({One(Members)});",
            10 => $"remove @unique({One(Members)}, name: \"{One(Names)}\");",
            11 => $"remove @check(name: \"{One(Names)}\");",
            12 => "remove @table;",
            _ => $"remove constraint \"{One(Names)}\";",
        };

    private string Member()
    {
        var isKey = _random.Next(12) == 0;

        var annotation = _random.Next(16) switch
        {
            0 => "@unique ",
            1 => $"@column(\"{One(Names)}\") ",
            2 => "@concurrency ",
            3 => "@generated ",
            4 => "@default(1) ",
            5 => "@min(0) ",
            6 => "@max_length(3) ",
            7 => $"@unique(name: \"{One(Names)}\") ",
            _ => "",
        };

        var fill = _random.Next(16) switch
        {
            0 => " = 1",
            1 => " = \"t\"",
            2 => " = std::now()",
            3 => " = todo",
            _ => "",
        };

        return $"{(isKey ? "@primary " : "")}{annotation}{One(Members)}: {One(Types)}"
            + $"{(_random.Next(3) == 0 ? "?" : "")}{fill};";
    }

    private string Entity() => Seldom() ? $"{One(Modules)}.{One(Entities)}" : One(Entities);

    private string Removal() => One(["keep", "restore", "drop"]);

    private string Schema() => Seldom() ? $"@schema(\"{One(Names)}\") " : "";

    private string Table() =>
        _random.Next(10) switch
        {
            0 => $"@table(\"{One(Names)}\") ",
            1 => $"@table(\"{One(Names)}\", schema: \"{One(Names)}\") ",
            _ => "",
        };

    private bool Seldom() => _random.Next(5) == 0;

    private string One(string[] choices) => choices[_random.Next(choices.Length)];
}
