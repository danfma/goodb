using System;
using System.Linq;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The name of a <c>group</c>, as authored in snake_case, and what it is called in C#.</summary>
internal readonly record struct GroupName
{
    private GroupName(string authored) => Authored = authored;

    public string Authored { get; }

    /// <summary>The property of the session that reaches the group.</summary>
    public string PropertyName => Naming.ToPascalCase(Authored);

    /// <summary>The struct that holds the group's units.</summary>
    public string TypeName => PropertyName + "Group";

    /// <summary>
    /// The result type the generator declares for a unit: two groups may hold a unit of one name, so it carries
    /// the group's (022 FR-007).
    /// </summary>
    public static string ResultTypeName(GroupName? group, string methodName) =>
        group?.PropertyName + methodName + "Result";

    /// <summary>The record of a nested shape: it carries the names of the records around it.</summary>
    public static string NestedTypeName(string parentType, string member) =>
        parentType + Naming.ToPascalCase(member);

    /// <summary>
    /// Any name but an empty one: the parser reports a name that is not snake_case (ORM052) and goes on parsing
    /// the group.
    /// </summary>
    public static GroupName From(string authored) =>
        string.IsNullOrEmpty(authored)
            ? throw new ArgumentException("A group has a name.", nameof(authored))
            : new GroupName(authored);

    public static implicit operator string(GroupName self) => self.Authored;

    public static bool IsSnakeCase(string name) =>
        name.Length > 0
        && char.IsLower(name[0])
        && name.All(x => char.IsLower(x) || char.IsDigit(x) || x == '_');
}
