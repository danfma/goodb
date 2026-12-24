using System;
using System.Linq;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Groups;

/// <summary>The name of a <c>group</c>, as authored in snake_case, and what it is called in C#.</summary>
internal readonly record struct GroupName
{
    private GroupName(string authored) => Authored = authored;

    public string Authored { get; }

    /// <summary>The property of the session that reaches the group.</summary>
    public string PropertyName => Naming.ToPascalCase(Authored);

    /// <summary>The struct that holds the group's units.</summary>
    public string TypeName => PropertyName + "Group";

    public static GroupName From(string authored) =>
        string.IsNullOrEmpty(authored)
            ? throw new ArgumentException("A group has a name.", nameof(authored))
            : new GroupName(authored);

    public static bool IsSnakeCase(string name) =>
        name.Length > 0
        && char.IsLower(name[0])
        && name.All(x => char.IsLower(x) || char.IsDigit(x) || x == '_');
}
