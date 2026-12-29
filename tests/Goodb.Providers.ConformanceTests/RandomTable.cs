using System.Globalization;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A member of the entity <c>Item</c> of a <see cref="RandomTable"/>.</summary>
internal sealed record RandomMember(string Name, string Type)
{
    public bool IsOptional { get; init; }

    public bool HasDefault { get; init; }

    public bool IsUnique { get; init; }

    public string? UniqueName { get; init; }

    public bool IsBounded { get; init; }

    public string? Column { get; init; }

    public bool IsReference => Type == "Other";

    public bool IsNumeric =>
        Type is "Byte" or "Short" or "Int" or "Long" or "Float" or "Double" or "Decimal";

    public string Declaration =>
        $"{Name}: {Type}{(IsOptional ? "?" : "")}"
        + (
            IsUnique
                ? UniqueName is null
                    ? " @unique"
                    : $" @unique(name: \"{UniqueName}\")"
                : ""
        )
        + (IsBounded ? Bound : "")
        + (HasDefault ? $" @default({Default})" : "")
        + (Column is null ? "" : $" @column(\"{Column}\")")
        + ";";

    private string Bound => Type == "String" ? " @max_length(10)" : " @min(0) @max(100)";

    private string Default =>
        Type switch
        {
            "Bool" => "true",
            "String" or "Char" => "\"d\"",
            "Date" => "\"2024-02-02\"",
            _ => "7",
        };

    /// <summary>The value of the row numbered <paramref name="row"/>, a literal of SQL, distinct from row to row.</summary>
    public string Value(int row) =>
        Type switch
        {
            "Bool" => row % 2 == 0 ? "TRUE" : "FALSE",
            "String" => $"'s{row}'",
            "Char" => $"'{(char)('a' + row)}'",
            "Date" => $"DATE '2024-01-0{row}'",
            _ => row.ToString(CultureInfo.InvariantCulture),
        };

    /// <summary>What fills the rows that are there, as <c>ColumnDef.Default</c> holds a literal.</summary>
    public string Fill =>
        Type switch
        {
            "Bool" => "TRUE",
            "String" or "Char" => "'z'",
            "Date" => "DATE '2024-03-03'",
            "Decimal" => "'50'",
            "Other" => "1",
            _ => "50",
        };
}

/// <summary>
/// The entity <c>Item</c> of a schema, drawn at random, and one that it can be taken to without losing a row.
/// </summary>
internal sealed record RandomTable(IReadOnlyList<RandomMember> Members)
{
    private static readonly string[] Types =
    [
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Char",
        "String",
        "Bool",
        "Date",
        "Other",
    ];

    public string? Table { get; init; }

    public bool HasPairUnique { get; init; }

    /// <summary>Two numeric members that a check of the entity holds to each other, if there is one.</summary>
    public (string Low, string High)? Check { get; init; }

    public string Schema
    {
        get
        {
            var table = Table is null ? "" : $"@table(\"{Table}\") ";

            var rules = new List<string>();

            if (HasPairUnique)
            {
                rules.Add("unique(id, extra);");
            }

            if (Check is { } pair)
            {
                rules.Add($"check({pair.Low} <= {pair.High});");
            }

            var block = rules.Count == 0 ? "" : $" rules {{ {string.Join(' ', rules)} }}";

            return "module app; entity Other { id: Int @primary; } "
                + $"{table}entity Item {{ id: Int @primary; extra: Int; "
                + string.Join(' ', Members.Select(x => x.Declaration))
                + $"{block} }}";
        }
    }

    public static RandomTable Draw(Random random)
    {
        var members = Enumerable
            .Range(0, random.Next(2, 9))
            .Select(x => Member(random, "c" + x))
            .ToList();

        var numeric = members.Where(x => x.IsNumeric).Take(2).ToList();

        return new RandomTable(members)
        {
            HasPairUnique = Chance(random, 4),
            Check =
                numeric.Count == 2 && Compare(numeric[0], numeric[1]) && Chance(random, 2)
                    ? (numeric[0].Name, numeric[1].Name)
                    : null,
        };
    }

    public RandomTable Change(Random random)
    {
        var kept = Members.Where(x => !Chance(random, 6)).Select(x => Changed(random, x)).ToList();

        var added = Enumerable
            .Range(0, random.Next(0, 4))
            .Select(x => Added(random, "n" + x))
            .ToList();

        var check =
            Check is { } pair
            && kept.FirstOrDefault(x => x.Name == pair.Low) is { } low
            && kept.FirstOrDefault(x => x.Name == pair.High) is { } high
            && Compare(low, high)
            // A NULL that is filled could break the check.
            && !Filled(pair.Low, low)
            && !Filled(pair.High, high)
            && !Chance(random, 4)
                ? Check
                : null;

        return new RandomTable([.. kept, .. added])
        {
            Table = Chance(random, 4) ? "item_renamed" : Table,
            HasPairUnique = Chance(random, 3) ? !HasPairUnique : HasPairUnique,
            Check = check,
        };
    }

    private bool Filled(string name, RandomMember now) =>
        !now.IsOptional && Members.Single(x => x.Name == name).IsOptional;

    // A schema refuses a comparison of a Decimal with a real number.
    private static bool Compare(RandomMember low, RandomMember high) =>
        !(low.Type == "Decimal" && high.Type is "Float" or "Double")
        && !(high.Type == "Decimal" && low.Type is "Float" or "Double");

    private static bool Chance(Random random, int oneIn) => random.Next(oneIn) == 0;

    private static RandomMember Member(Random random, string name)
    {
        var type = Types[random.Next(Types.Length)];
        var member = new RandomMember(name, type) { IsOptional = Chance(random, 2) };

        return member.IsReference
            ? member
            : member with
            {
                HasDefault = Chance(random, 3),
                IsUnique = type != "Bool" && Chance(random, 4),
                IsBounded = (member.IsNumeric || type == "String") && Chance(random, 3),
            };
    }

    // A new column is one value in every row that is there, so only one that may be NULL can be unique.
    private static RandomMember Added(Random random, string name)
    {
        var member = Member(random, name);

        return member with
        {
            IsUnique = member.IsUnique && member.IsOptional && !member.HasDefault,
        };
    }

    private static RandomMember Changed(Random random, RandomMember member)
    {
        var changed = member;

        if (Chance(random, 3))
        {
            var wider = member.Type switch
            {
                "Byte" => "Short",
                "Short" => "Int",
                "Int" => Chance(random, 2) ? "Long" : "Decimal",
                "Long" => "Decimal",
                "Float" => "Double",
                "Char" => "String",
                _ => member.Type,
            };

            changed = changed with { Type = wider };
        }

        if (Chance(random, 4))
        {
            changed = changed with { IsOptional = !changed.IsOptional };
        }

        if (!changed.IsReference && Chance(random, 4))
        {
            changed = changed with { HasDefault = !changed.HasDefault };
        }

        if (!changed.IsReference && changed.Type != "Bool" && Chance(random, 4))
        {
            changed = changed with { IsUnique = !changed.IsUnique, UniqueName = null };
        }
        else if (changed.IsUnique && Chance(random, 4))
        {
            changed = changed with { UniqueName = "named_" + changed.Name };
        }

        if ((changed.IsNumeric || changed.Type == "String") && Chance(random, 4))
        {
            changed = changed with { IsBounded = !changed.IsBounded };
        }

        if (Chance(random, 5))
        {
            changed = changed with { Column = "renamed_" + changed.Name };
        }

        return changed;
    }
}
