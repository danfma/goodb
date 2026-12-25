using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Language.Tests.Replay.Model;

namespace Goodb.Language.Tests.Replay;

// Statements over so few names that most of them meet what an earlier one did. They mostly name what the schema of the
// accepted files has, so that long histories are reached, and now and then what it may not have.
internal sealed class RandomMigrations(int seed)
{
    private static readonly string[] Modules = ["m", "n", "o"];
    private static readonly string[] Entities = ["A", "B", "C", "D"];
    private static readonly string[] Members = ["id", "a", "b", "c"];
    private static readonly string[] Names = ["x", "y", "a", "a_id", "b"];
    private static readonly string[] Values = ["Int", "String", "Uuid", "Long"];

    private readonly Random _random = new(seed);

    private SchemaByIdentity _schema = new();

    public string Migration(SchemaByIdentity schema)
    {
        _schema = schema;

        return string.Join(
            "\n",
            Enumerable.Range(0, 1 + Math.Max(0, _random.Next(7) - 3)).Select(_ => Statement())
        );
    }

    private string Statement() =>
        _random.Next(24) switch
        {
            0 => $"module {Module()};",
            1 => $"create {Schema()}module {One(Modules)};",
            2 => $"alter {Schema()}module {Module()}{(Seldom() ? " { remove @schema; }" : ";")}",
            3 => $"rename module {Module()} to {One(Modules)};",
            4 => $"{Removal()} module {Module()};",
            5 or 6 or 7 or 8 => Create(),
            9 or 10 or 11 => $"rename entity {Entity()} to {Destination()};",
            12 => $"keep entity {Entity()};",
            13 => $"restore entity {Entity(x => x.IsKept)};",
            14 => $"drop entity {Entity()};",
            15 => Seldom() ? $"declare {{ {Create()} }} run {{ sql {{ SELECT 1 }} }}" : "todo;",
            _ => Alteration(),
        };

    private string Create() =>
        $"create {Table()}{(Seldom() ? $"@unique({One(Members)}, {One(Members)}{Named()}) " : "")}"
        + $"entity {Destination()} {{ {(Seldom() ? "" : "@primary id: Int; ")}"
        + string.Join(" ", Enumerable.Range(0, _random.Next(4)).Select(_ => Member(One(Members))))
        + " }";

    private string Alteration()
    {
        var entity = Pick(_schema.Entities);
        var changes = Enumerable.Range(0, 1 + Math.Max(0, _random.Next(5) - 2));

        return entity is null || Seldom()
            ? $"alter {Table()}entity {Entity()} {{ {Change(null)} }}"
            : $"alter {Table()}entity {Written(entity)} {{ "
                + string.Join(" ", changes.Select(_ => Change(entity)))
                + " }";
    }

    private string Change(EntityObject? entity)
    {
        var live = Pick(entity?.Members.Where(x => !x.IsKept))?.Name ?? One(Members);
        var kept = Pick(entity?.Members.Where(x => x.IsKept));

        // A kept entity takes these two alone.
        return _random.Next(entity is { IsKept: true } && !Seldom() ? 3 : 19) switch
        {
            0 => $"drop {(kept is not null && !Seldom() ? kept.Name : live)};",
            1 or 2 => $"remove constraint \"{ConstraintName(entity)}\";",
            3 or 4 => $"add {Member(One(Members))}",
            5 => $"alter {Member(live)}",
            6 or 7 => Restore(kept),
            8 => $"rename {live} to {One(Members)};",
            9 or 10 or 11 => $"keep {live};",
            12 => $"add @{(Seldom() ? "primary" : "unique")}({live}, {One(Members)}{Named()});",
            13 => $"add @check({live} > 0, name: \"{One(Names)}\");",
            14 => $"add @unique({live}{Named()});",
            15 => $"remove @{(Seldom() ? "primary" : "unique")}({live});",
            16 => $"remove @unique({live}, name: \"{ConstraintName(entity)}\");",
            17 => $"remove @check(name: \"{ConstraintName(entity)}\");",
            _ => "remove @table;",
        };
    }

    // Mostly as what it was, now and then as something else.
    private string Restore(MemberObject? kept)
    {
        if (kept is null || Seldom())
        {
            return $"restore {Member(kept?.Name ?? One(Members))}";
        }

        var type = kept is { IsReference: true, Target: { IsDropped: false } target }
            ? target.Name
            : One(Values);

        return $"restore {Column()}{kept.Name}: {type}?;";
    }

    private string Member(string name)
    {
        var isReference = _random.Next(3) == 0;
        var type = isReference ? Pick(_schema.Entities)?.Name ?? One(Entities) : One(Values);

        if (isReference && Seldom())
        {
            type = One(Entities);
        }

        var annotation = _random.Next(16) switch
        {
            0 => "@unique ",
            1 => $"@unique(name: \"{One(Names)}\") ",
            2 => $"@unique @unique(name: \"{One(Names)}\") ",
            _ => "",
        };

        if (isReference)
        {
            annotation = "";
        }
        else if (Seldom() && type == "Int")
        {
            annotation += _random.Next(3) switch
            {
                0 => "@min(0) ",
                1 => "@default(1) ",
                _ => "@concurrency ",
            };
        }

        return $"{annotation}{Column()}{name}: {type}{(_random.Next(3) > 0 ? "?" : "")};";
    }

    private string ConstraintName(EntityObject? entity)
    {
        var names =
            entity
                ?.Rules.Select(entity.NameOf)
                .Concat(entity.Members.SelectMany(x => x.KeptUniques))
                .ToList()
            ?? [];

        return names.Count > 0 && !Seldom() ? names[_random.Next(names.Count)] : One(Names);
    }

    private string Module() =>
        Pick(_schema.Modules)?.Name is { } name && !Seldom() ? name : One(Modules);

    private string Entity(Func<EntityObject, bool>? wanted = null) =>
        Pick(wanted is null ? _schema.Entities : _schema.Entities.Where(wanted)) is { } entity
        && !Seldom()
            ? Written(entity)
            : $"{Module()}.{One(Entities)}";

    // A name for a new or a moved entity.
    private string Destination() => $"{Module()}.{One(Entities)}";

    private static string Written(EntityObject entity) => entity.QualifiedName;

    private string Removal() => One(["keep", "restore", "drop"]);

    private string Schema() => Seldom() ? $"@schema(\"{One(Names)}\") " : "";

    private string Table() =>
        _random.Next(16) switch
        {
            0 => $"@table(\"{One(Names)}\") ",
            1 => $"@table(\"{One(Names)}\", schema: \"{One(Names)}\") ",
            _ => "",
        };

    private string Column() => _random.Next(10) == 0 ? $"@column(\"{One(Names)}\") " : "";

    private string Named() => Seldom() ? $", name: \"{One(Names)}\"" : "";

    private bool Seldom() => _random.Next(8) == 0;

    private T? Pick<T>(IEnumerable<T>? choices)
        where T : class
    {
        var all = choices?.ToList() ?? [];

        return all.Count == 0 ? null : all[_random.Next(all.Count)];
    }

    private string One(string[] choices) => choices[_random.Next(choices.Length)];
}
