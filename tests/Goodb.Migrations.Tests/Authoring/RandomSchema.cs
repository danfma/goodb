#pragma warning disable CA1305, CA1310 // Texts of a test, in ASCII alone.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// A schema of two modules, and changes of it. Names, columns and tables are drawn from a few, so that they collide,
/// come back and pass from one thing to another.
/// </summary>
internal sealed record RandomSchema(
    IReadOnlyDictionary<string, string?> Modules,
    IReadOnlyList<RandomEntity> Entities
)
{
    private static readonly string[] EntityNames = ["Alpha", "Beta", "Gamma", "Delta"];

    private static readonly string[] MemberNames =
    [
        "code",
        "name",
        "rank",
        "note",
        "owner",
        "peer",
    ];

    private static readonly string[] Columns = ["col_a", "col_b", "name", "rank_of"];

    private static readonly string[] Tables = ["t1", "t2", "alpha", "beta"];

    private static readonly string[] Types =
    [
        "Int",
        "Long",
        "Short",
        "String",
        "Char",
        "Bool",
        "Uuid",
        "Double",
        "Decimal",
        "DateTime",
        "Set<String>",
        "Set<Decimal>",
        "List<DateTime>",
        "List<Int>",
        "Map<String, Long>",
    ];

    public static RandomSchema Empty { get; } =
        new(new Dictionary<string, string?> { ["m"] = null, ["n"] = null }, []);

    public static RandomSchema Start(Random random)
    {
        var schema = Empty;

        for (var i = 0; i < 2 + random.Next(4); i++)
        {
            schema = schema.WithEntity(random);
        }

        for (var i = 0; i < random.Next(6); i++)
        {
            schema = schema.Changed(random);
        }

        return schema;
    }

    public RandomSchema Changed(Random random)
    {
        if (Entities.Count == 0 || random.Next(8) == 0)
        {
            return WithEntity(random);
        }

        var at = random.Next(Entities.Count);
        var entity = Entities[at];

        return random.Next(12) switch
        {
            0 => this with { Entities = [.. Entities.Where(x => x != entity)] },
            1 => random.Next(3) == 0
                ? Rescheduled(random)
                : With(at, entity with { Table = Maybe(random, Tables) }),
            2 => random.Next(3) == 0
                ? Renamed(random, at)
                : With(at, entity with { Key = Key(random) }),
            3 => With(
                at,
                entity with
                {
                    Uniques = Toggled(entity, random),
                    Check = random.Next(2) == 0,
                }
            ),
            4 or 5 => With(at, entity.WithMember(Member(random, entity))),
            6 => random.Next(5) == 0 ? Without(entity.Module) : With(at, entity.Without(random)),
            7 => With(at, entity.MovedMember(random, MemberNames)),
            _ => With(at, entity.Altered(random, this)),
        };
    }

    public IEnumerable<(string Path, string Text)> Files() =>
        // A module without entities is one that the project does not declare.
        Modules
            .Where(x => Entities.Any(y => y.Module == x.Key))
            .Select(x => ($"schema/{x.Key}.goql", Text(x.Key, x.Value)));

    private string Text(string module, string? databaseSchema)
    {
        var text = new StringBuilder();

        var annotation = databaseSchema is null ? "" : $" @schema(\"{databaseSchema}\")";

        text.AppendLine($"module {module}{annotation};");

        var entities = Entities.Where(x => x.Module == module).ToList();

        foreach (var entity in entities)
        {
            text.AppendLine(entity.Text(entities));
        }

        return text.ToString();
    }

    private RandomSchema With(int at, RandomEntity entity) =>
        this with
        {
            Entities = [.. Entities.Select((x, i) => i == at ? entity : x)],
        };

    private RandomSchema Without(string module) =>
        this with
        {
            Entities = [.. Entities.Where(x => x.Module != module)],
        };

    private RandomSchema Rescheduled(Random random)
    {
        var module = random.Next(2) == 0 ? "m" : "n";

        var modules = new Dictionary<string, string?>(Modules)
        {
            [module] = Maybe(random, ["s1", "s2", module]),
        };

        return this with
        {
            Modules = modules,
        };
    }

    private RandomSchema Renamed(Random random, int at)
    {
        var entity = Entities[at];
        var name = EntityNames[random.Next(EntityNames.Length)];

        if (Entities.Any(x => x.Module == entity.Module && x.Name == name))
        {
            return this;
        }

        return With(at, entity with { Name = name });
    }

    private RandomSchema WithEntity(Random random)
    {
        var module = random.Next(3) == 0 ? "n" : "m";
        var name = EntityNames[random.Next(EntityNames.Length)];

        if (Entities.Any(x => x.Module == module && x.Name == name))
        {
            return this;
        }

        var entity = new RandomEntity(module, name, Key(random), null, [], [], false);

        for (var i = 0; i < random.Next(4); i++)
        {
            entity = entity.WithMember(Member(random, entity));
        }

        if (random.Next(8) == 0)
        {
            entity = entity with { Table = Tables[random.Next(Tables.Length)] };
        }

        return this with
        {
            Entities = [.. Entities, entity],
        };
    }

    public RandomMember Member(Random random, RandomEntity entity)
    {
        var name = MemberNames[random.Next(MemberNames.Length)];

        var targets = Entities
            .Where(x => x.Module == entity.Module)
            .Select(x => x.Name)
            .Append(entity.Name)
            .ToList();

        var type =
            name is "owner" or "peer" || random.Next(8) == 0
                ? targets[random.Next(targets.Count)]
                : Types[random.Next(Types.Length)];

        return new RandomMember(name, type, random.Next(2) == 0)
        {
            Unique = random.Next(6) == 0 ? (random.Next(4) == 0 ? "named" : "") : null,
            Bound = random.Next(5) == 0 ? random.Next(1, 4) * 10 : null,
            HasDefault = random.Next(6) == 0,
            DefaultAt = random.Next(3),
            IsConcurrency = random.Next(10) == 0,
            Column = random.Next(8) == 0 ? Columns[random.Next(Columns.Length)] : null,
        };
    }

    private static string? Maybe(Random random, string[] values) =>
        random.Next(3) == 0 ? null : values[random.Next(values.Length)];

    private static RandomKey Key(Random random) =>
        random.Next(10) switch
        {
            0 => RandomKey.Composite,
            1 => RandomKey.None,
            2 => RandomKey.Long,
            3 => RandomKey.Uuid,
            4 => RandomKey.Generated,
            5 => RandomKey.Named,
            _ => RandomKey.Int,
        };

    private static IReadOnlyList<string> Toggled(RandomEntity entity, Random random)
    {
        var names = entity.Members.Select(x => x.Name).ToList();

        if (names.Count < 2 || random.Next(3) == 0)
        {
            return [];
        }

        var first = names[random.Next(names.Count)];
        var second = names[random.Next(names.Count)];

        if (first == second)
        {
            return [];
        }

        var name = random.Next(4) == 0 ? ", name: \"pair\"" : "";

        return [$"{first}, {second}{name}"];
    }
}

internal enum RandomKey
{
    Int,
    Long,
    Uuid,
    Generated,
    Named,
    Composite,
    None,
}

internal sealed record RandomEntity(
    string Module,
    string Name,
    RandomKey Key,
    string? Table,
    IReadOnlyList<RandomMember> Members,
    IReadOnlyList<string> Uniques,
    bool Check
)
{
    public RandomEntity WithMember(RandomMember member) =>
        Members.Any(x => x.Name == member.Name)
            ? this
            : this with
            {
                Members = [.. Members, member],
            };

    public RandomEntity Without(Random random)
    {
        if (Members.Count == 0)
        {
            return this;
        }

        var gone = Members[random.Next(Members.Count)];

        return this with
        {
            Members = [.. Members.Where(x => x != gone)],
        };
    }

    public RandomEntity MovedMember(Random random, string[] names)
    {
        var name = names[random.Next(names.Length)];

        if (Members.Count == 0 || Members.Any(x => x.Name == name))
        {
            return this;
        }

        var moved = Members[random.Next(Members.Count)];
        var column = random.Next(2) == 0 ? moved.Column ?? moved.Name : moved.Column;

        return this with
        {
            Members =
            [
                .. Members.Select(x => x == moved ? x with { Name = name, Column = column } : x),
            ],
        };
    }

    public RandomEntity Altered(Random random, RandomSchema schema)
    {
        if (Members.Count == 0)
        {
            return this;
        }

        var old = Members[random.Next(Members.Count)];
        var other = schema.Member(random, this);

        var changed = random.Next(8) switch
        {
            0 => old with { IsOptional = !old.IsOptional },
            1 => old with { Type = other.Type },
            2 => old with
            {
                Unique = other.Unique is null && old.Unique is null ? "" : other.Unique,
            },
            3 => old with { Bound = other.Bound },
            4 => old with { HasDefault = !old.HasDefault },
            5 => old with { DefaultAt = other.DefaultAt, IsConcurrency = !old.IsConcurrency },
            6 => old with { Column = other.Column },
            _ => old with { IsOptional = false, Unique = "", Type = other.Type },
        };

        return this with
        {
            Members = [.. Members.Select(x => x == old ? changed : x)],
        };
    }

    public string Text(IReadOnlyList<RandomEntity> module)
    {
        var members = Members
            .Select(x => (Member: x, Line: x.Text(module)))
            .Where(x => x.Line is not null)
            .ToList();

        var names = members.Select(x => x.Member.Name).ToList();
        var text = new StringBuilder();

        if (Table is not null)
        {
            text.Append($"@table(\"{Table}\") ");
        }

        var rules = new List<string>();

        foreach (
            var unique in Uniques.Where(x =>
                x.Split(", ").All(y => y.StartsWith("name:") || names.Contains(y))
            )
        )
        {
            rules.Add($"unique({unique});");
        }

        var compared = members
            .Where(x => char.IsLower(x.Member.Name[0]))
            .GroupBy(x => x.Member.Type, x => x.Member.Name)
            .Select(x => x.Take(2).ToList())
            .FirstOrDefault(x => x.Count == 2);

        if (Check && compared is not null)
        {
            rules.Add($"check({compared[0]} != {compared[1]});");
        }

        if (Key == RandomKey.Composite)
        {
            rules.Add("primary(id, part);");
        }

        text.Append($"entity {Name} {{ ").Append(KeyText());

        foreach (var (_, line) in members)
        {
            text.Append(line).Append(' ');
        }

        if (rules.Count > 0)
        {
            text.Append("rules { ").Append(string.Join(" ", rules)).Append(" } ");
        }

        return text.Append('}').ToString();
    }

    private string KeyText() =>
        Key switch
        {
            RandomKey.Int => "id: Int @primary; ",
            RandomKey.Long => "id: Long @primary; ",
            RandomKey.Uuid => "id: Uuid @primary; ",
            RandomKey.Generated => "id: Int @primary @generated; ",
            RandomKey.Named => "id: Int @primary(name: \"the_key\"); ",
            RandomKey.Composite => "id: Int; part: Int; ",
            _ => "id: Int; ",
        };
}

internal sealed record RandomMember(string Name, string Type, bool IsOptional)
{
    public string? Unique { get; init; }

    public int? Bound { get; init; }

    public bool HasDefault { get; init; }

    public int DefaultAt { get; init; }

    public bool IsConcurrency { get; init; }

    public string? Column { get; init; }

    /// <summary>Its declaration, or null when it refers to an entity that cannot be referred to.</summary>
    public string? Text(IReadOnlyList<RandomEntity> module)
    {
        var mark = IsOptional ? "?" : "";
        var column = Column is null ? "" : $" @column(\"{Column}\")";

        if (char.IsUpper(Type[0]) && !IsValueType(Type))
        {
            var target = module.FirstOrDefault(x => x.Name == Type);

            return target is null || target.Key is RandomKey.Composite or RandomKey.None
                ? null
                : $"{Name}: {Type}{mark}{column}{UniqueText()};";
        }

        var annotations = column + (Type.Contains('<') ? "" : UniqueText());

        if (Bound is { } bound && Type is "Int" or "Long" or "Short" or "Double" or "Decimal")
        {
            annotations += $" @max({bound})";
        }

        if (Bound is { } length && Type == "String")
        {
            annotations += $" @max_length({length})";
        }

        if (IsConcurrency && Type == "Int" && !IsOptional)
        {
            return $"{Name}: Int{annotations} @concurrency;";
        }

        if (HasDefault && DefaultOf(Type) is { } value)
        {
            annotations += $" @default({value})";
        }

        return $"{Name}: {Type}{mark}{annotations};";
    }

    private string UniqueText() =>
        Unique switch
        {
            null => "",
            "" => " @unique",
            _ => $" @unique(name: \"{Name}_is_{Unique}\")",
        };

    private static bool IsValueType(string type) =>
        type
            is "Int"
                or "Long"
                or "Short"
                or "String"
                or "Char"
                or "Bool"
                or "Uuid"
                or "Double"
                or "Decimal"
                or "DateTime";

    private string? DefaultOf(string type) =>
        type switch
        {
            "Int" or "Long" or "Short" => $"{DefaultAt}",
            "Double" or "Decimal" => $"{DefaultAt}.5",
            "String" => new[] { "\"\"", "\"a \\\"b\\\" c\"", "\"it's\\n\"" }[DefaultAt],
            "Char" => "\"x\"",
            "Bool" => DefaultAt == 0 ? "false" : "true",
            _ => null,
        };
}
