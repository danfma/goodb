namespace Goodb.SourceGeneration.Parsing.Types;

/// <summary>The name of a type as it may be written: by itself, or as <c>module.Name</c> (049).</summary>
internal readonly record struct QualifiedTypeName
{
    private QualifiedTypeName(string? module, string name)
    {
        Module = module;
        Name = name;
    }

    /// <summary>The module written in front of it, or null.</summary>
    public string? Module { get; }

    /// <summary>The name without it.</summary>
    public string Name { get; }

    public static QualifiedTypeName Of(string? module, string name) => new(module, name);

    public void Deconstruct(out string? module, out string name)
    {
        module = Module;
        name = Name;
    }

    public static QualifiedTypeName Parse(string written)
    {
        var point = written.LastIndexOf('.');

        return point < 0
            ? new QualifiedTypeName(null, written)
            : new QualifiedTypeName(written.Substring(0, point), written.Substring(point + 1));
    }

    public static string Join(string module, string name) => module + "." + name;

    /// <summary>
    /// Whether a name that is no value type can only be a mistyped one: it starts in lower case, which the name of an
    /// entity or of a scalar does not. The module in front of a name says nothing of that.
    /// </summary>
    public static bool LooksLikeValueType(string written) =>
        Parse(written).Name is { Length: > 0 } name && char.IsLower(name[0]);

    /// <summary>The name as a file of <paramref name="module"/> says it: without its own module.</summary>
    public string SeenFrom(string module) => Module is null || Module == module ? Name : ToString();

    public override string ToString() => Module is null ? Name : Join(Module, Name);
}
