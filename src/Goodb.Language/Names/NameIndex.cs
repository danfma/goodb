using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// The names of the files of a project, told by what reads them: a parser says what it knows where it reads a name, and
/// what resolves a name says what it found. A build keeps none, so it passes no index and pays for none. A name that
/// nothing resolved is not here.
/// </summary>
/// <param name="wants">
/// The files whose names are kept, or <see langword="null"/> for all of them: each name costs time and memory, and what
/// asks may want those of a few files of many.
/// </param>
/// <param name="keepsDeclarations">
/// Whether what text declares each name is kept, which only a hover asks, of one file.
/// </param>
internal sealed class NameIndex(
    System.Func<string, bool>? wants = null,
    bool keepsDeclarations = false
)
{
    private readonly Dictionary<string, string> _texts = new(System.StringComparer.Ordinal);

    private readonly Dictionary<string, SortedDictionary<int, Name>> _files = new(
        System.StringComparer.Ordinal
    );

    // What the parsers and the planners say of a declaration, for what shows it.
    private readonly Dictionary<(string File, int Name), TextSpan> _declarations = new();
    private readonly Dictionary<LocationInfo, string> _facts = new();

    private readonly List<(LocationInfo Location, string Written, string Module)> _types = [];
    private readonly List<(LocationInfo Location, string Module)> _qualifiers = [];

    private readonly List<(
        LocationInfo Location,
        string Written,
        string Module,
        string Entity
    )> _members = [];

    private readonly List<(
        LocationInfo Location,
        string Written,
        string Module,
        LocationInfo? ModuleLocation
    )> _functions = [];

    /// <summary>Whether the names of a file are kept.</summary>
    public bool Wants(string filePath) => wants is null || wants(filePath);

    /// <summary>Takes the text of a file, which tells whether a place holds the name that is said to be there.</summary>
    public void Read(string filePath, string text) => _texts[filePath] = text;

    /// <summary>The names of a file, in the order they are written.</summary>
    public IReadOnlyCollection<Name> Of(string filePath) =>
        _files.TryGetValue(filePath, out var names) ? names.Values : [];

    /// <summary>The name written at a place of a file: the one that holds it, or else the one that ends there.</summary>
    public Name? At(string filePath, int offset)
    {
        var ended = default(Name?);

        foreach (var name in Of(filePath))
        {
            var span = name.Location.TextSpan;

            if (span.Start > offset)
            {
                break;
            }

            if (offset < span.End)
            {
                return name;
            }

            ended = offset == span.End ? name : ended;
        }

        return ended;
    }

    /// <summary>Says what text declares what is named at <paramref name="name"/>.</summary>
    public void Covers(LocationInfo name, TextSpan declaration)
    {
        if (keepsDeclarations && Wants(name.FilePath))
        {
            _declarations[(name.FilePath, name.TextSpan.Start)] = declaration;
        }
    }

    /// <summary>The text that declares what is named at <paramref name="name"/>, when a parser said it.</summary>
    public TextSpan? DeclarationOf(LocationInfo name) =>
        _declarations.TryGetValue((name.FilePath, name.TextSpan.Start), out var span) ? span : null;

    /// <summary>
    /// Says the type of what is declared at <paramref name="declaration"/>, or the signature of the unit that is. The
    /// first that is said of a place stays.
    /// </summary>
    public void Describe(LocationInfo? declaration, string fact)
    {
        if (
            declaration is not null
            && Wants(declaration.FilePath)
            && !_facts.ContainsKey(declaration)
        )
        {
            _facts.Add(declaration, fact);
        }
    }

    public string? FactOf(LocationInfo declaration) =>
        _facts.TryGetValue(declaration, out var fact) ? fact : null;

    /// <summary>Says where <paramref name="kind"/> is declared.</summary>
    public void Declare(LocationInfo? location, string written, NameKind kind) =>
        Add(location, written, kind, location);

    /// <summary>
    /// Says what the name at <paramref name="location"/> names. The first that is said of a place stays. Nothing is kept
    /// when the name is not written there, as when a plan puts a name that it made up where another is.
    /// </summary>
    public void Add(
        LocationInfo? location,
        string written,
        NameKind kind,
        LocationInfo? declaration = null
    )
    {
        if (location is null || !IsWritten(location, written))
        {
            return;
        }

        if (!_files.TryGetValue(location.FilePath, out var names))
        {
            names = new SortedDictionary<int, Name>();
            _files[location.FilePath] = names;
        }

        if (!names.ContainsKey(location.TextSpan.Start))
        {
            names.Add(location.TextSpan.Start, new Name(location, kind, declaration));
        }
    }

    /// <summary>Says that a member of <paramref name="entity"/> is named; nothing when it has none of the name.</summary>
    public void Member(LocationInfo? location, string written, EntityModel entity)
    {
        var property = entity.Properties.FirstOrDefault(x => x.Name == written);
        var reference = entity.References.FirstOrDefault(x => x.Name == written);
        var declaration =
            property?.DeclaredAt
            ?? reference?.DeclaredAt
            ?? entity.Collections.FirstOrDefault(x => x.Name == written)?.NameLocation;

        if (declaration is not null)
        {
            Add(location, written, NameKind.Member, declaration);
        }
        else if (property is { IsOfTheTable: true } || reference is { IsOfTheTable: true })
        {
            Add(location, written, NameKind.BuiltinMember);
        }
    }

    /// <summary>A name of a type, whose meaning is known once every file is read: <see cref="Resolve"/>.</summary>
    public void Type(LocationInfo location, string written, string module)
    {
        if (Wants(location.FilePath))
        {
            _types.Add((location, written, module));
        }
    }

    /// <summary>A module written in front of a name, which other files may declare.</summary>
    public void Qualifier(LocationInfo location, string module)
    {
        if (Wants(location.FilePath))
        {
            _qualifiers.Add((location, module));
        }
    }

    /// <summary>A name of a member of an entity that may be of a file that is not read yet.</summary>
    public void MemberOf(LocationInfo location, string written, string module, string entity)
    {
        if (Wants(location.FilePath))
        {
            _members.Add((location, written, module, entity));
        }
    }

    /// <summary>A call of a function of the database, which may be of a file that is not read yet.</summary>
    /// <param name="location">Where the function is named.</param>
    /// <param name="written">Its name.</param>
    /// <param name="module">The module that declares it.</param>
    /// <param name="moduleLocation">Where the call names the module, or <see langword="null"/> when it does not.</param>
    public void Function(
        LocationInfo location,
        string written,
        string module,
        LocationInfo? moduleLocation
    )
    {
        if (Wants(location.FilePath))
        {
            _functions.Add((location, written, module, moduleLocation));
        }
    }

    /// <summary>Says what the names of types, members and functions mean, once every file is read.</summary>
    /// <param name="typeOf">
    /// What a module means by the name of a type, or <see langword="null"/> when it means nothing by it.
    /// </param>
    /// <param name="entityOf">The entity that a module means by a name, or <see langword="null"/>.</param>
    /// <param name="functionOf">Where a module declares the function of a name, or <see langword="null"/>.</param>
    /// <param name="moduleOf">Where a module is declared, or <see langword="null"/>.</param>
    public void Resolve(
        System.Func<string, string, (NameKind Kind, LocationInfo? Declaration)?> typeOf,
        System.Func<string, string, EntityModel?> entityOf,
        System.Func<string, string, FunctionPlace?> functionOf,
        System.Func<string, LocationInfo?> moduleOf
    )
    {
        foreach (var (location, written, module) in _types)
        {
            if (typeOf(module, written) is var (kind, declaration))
            {
                Add(location, QualifiedTypeName.Parse(written).Name, kind, declaration);
            }
        }

        foreach (var (location, module) in _qualifiers)
        {
            Add(location, module, NameKind.Module, moduleOf(module));
        }

        foreach (var (location, written, module, entity) in _members)
        {
            if (entityOf(module, entity) is { } owner)
            {
                Member(location, written, owner);
            }
        }

        foreach (var (location, written, module, moduleLocation) in _functions)
        {
            if (functionOf(module, written) is { } place)
            {
                Add(moduleLocation, module, NameKind.Module, place.Module);
                Add(location, written, NameKind.DatabaseFunction, place.Name);
            }
        }

        _types.Clear();
        _qualifiers.Clear();
        _members.Clear();
        _functions.Clear();
    }

    private bool IsWritten(LocationInfo location, string written)
    {
        var span = location.TextSpan;

        return span.Length == written.Length
            && _texts.TryGetValue(location.FilePath, out var text)
            && span.Start + span.Length <= text.Length
            && string.CompareOrdinal(text, span.Start, written, 0, span.Length) == 0;
    }
}
