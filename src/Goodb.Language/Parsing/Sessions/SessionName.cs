using System;
using System.Linq;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Sessions;

/// <summary>A session value as an entity or a unit reads it (041): its name, and the module that declares it (123).</summary>
internal readonly record struct SessionName
{
    private SessionName(string? module, string name)
    {
        Module = module;
        Name = name;
    }

    /// <summary>The module, or null for that of who reads it.</summary>
    public string? Module { get; }

    /// <summary>The name after <c>session.</c>.</summary>
    public string Name { get; }

    /// <summary>As it is written: <c>session.name</c>, or <c>module.session.name</c>.</summary>
    public string Written =>
        Module is null
            ? SessionExpression.Prefix + Name
            : Module + "." + SessionExpression.Prefix + Name;

    /// <summary>The value with its module, where one that names none is of <paramref name="module"/>.</summary>
    public SessionName Of(string module) => Module is null ? InModule(module, Name) : this;

    /// <summary>The value as <paramref name="module"/> writes it: its own module is not named.</summary>
    public SessionName SeenFrom(string module) => Module == module ? Own(Name) : this;

    /// <summary>The value of that name of the module that reads it.</summary>
    public static SessionName Own(string name) => new(module: null, Checked(name));

    /// <summary>The value of that name that <paramref name="module"/> declares.</summary>
    public static SessionName InModule(string module, string name) =>
        new(Checked(module), Checked(name));

    /// <summary>The value that <paramref name="written"/> names, or null for what names none.</summary>
    public static SessionName? Parse(string written)
    {
        var parts = written.Split('.');

        return parts.Any(string.IsNullOrWhiteSpace)
            ? null
            : parts.Length switch
            {
                2 when parts[0] == SessionExpression.Library => Own(parts[1]),
                3 when parts[1] == SessionExpression.Library => InModule(parts[0], parts[2]),
                _ => null,
            };
    }

    private static string Checked(string name) =>
        string.IsNullOrWhiteSpace(name)
            ? throw new ArgumentException(
                "A session value and its module have a name.",
                nameof(name)
            )
            : name;
}
