using System.Linq;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>A declaration of a session value as a file writes it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">The type as written.</param>
/// <param name="IsOptional">Whether a <c>?</c> follows the type.</param>
/// <param name="Setting">The text of <c>@setting</c>, or null without one.</param>
/// <param name="Location">Where it is named.</param>
internal sealed record SessionDeclaration(
    string Name,
    string Type,
    bool IsOptional,
    string? Setting,
    LocationInfo Location
)
{
    /// <summary>The declaration that was read, or null for one that names no type.</summary>
    public static SessionDeclaration? Of(SessionSyntax syntax, TokenStream tokens)
    {
        if (syntax.Type is not { } type)
        {
            return null;
        }

        var setting = syntax
            .Annotations.Where(x => x.Name == AnnotationCatalog.Setting && x.Arguments.Count > 0)
            .Select(x => TextLiteral.DecodeSchema(x.Arguments[0].Value))
            .FirstOrDefault();

        return new SessionDeclaration(
            syntax.Name.Text,
            type.Text,
            syntax.IsOptional,
            setting,
            tokens.LocationOf(syntax.Name)
        );
    }
}

/// <summary>What a session value of one file needs of it to be judged.</summary>
/// <param name="FilePath">The file.</param>
/// <param name="Module">Its module.</param>
/// <param name="Declarations">Its session values.</param>
/// <param name="Scalars">Its scalars.</param>
internal sealed record SessionFile(
    string FilePath,
    string Module,
    IReadOnlyList<SessionDeclaration> Declarations,
    IReadOnlyList<ScalarDeclaration> Scalars
);

/// <summary>
/// The session values of every module (041), and what is wrong with them. Two of a module that name one setting are
/// refused, since the value of one would be what the other reads. Several modules may read one setting, as the tenant of
/// them all: a session that is opened with their records refuses values that differ.
/// </summary>
internal static class SessionResolution
{
    private static readonly Regex Setting = new(
        @"^[A-Za-z_][A-Za-z0-9_$]*(\.[A-Za-z_][A-Za-z0-9_$]*)+\z",
        RegexOptions.CultureInvariant
    );

    public static readonly string[] Types =
    [
        "String",
        "Char",
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Bool",
        "Uuid",
        "DateTime",
        "LocalDateTime",
        "Date",
        "Time",
    ];

    /// <param name="files">Every file of the project, in the order given.</param>
    /// <param name="namesOf">The aliases of the module of a file, by its place.</param>
    /// <returns>The values of each module, and the problems of each file by its place.</returns>
    public static (
        ILookup<string, SessionValueModel> Values,
        ILookup<int, DiagnosticInfo> Problems
    ) Of(IReadOnlyList<SessionFile> files, System.Func<int, ModuleNames> namesOf)
    {
        var problems = new List<(int File, DiagnosticInfo Problem)>();
        var values = new List<(string Module, SessionValueModel Value)>();
        var taken = new TakenNames();

        // In the order of the paths, so that which of two is told does not depend on the order given.
        var ordered = files
            .Select((File, Index) => (File, Index))
            .OrderBy(x => x.File.FilePath, System.StringComparer.Ordinal)
            .ToList();

        foreach (var (file, index) in ordered)
        {
            foreach (var declared in file.Declarations)
            {
                var names = namesOf(index);
                var named = NameOf(declared.Type, names);
                var type = TypeOf(named, names, ordered.Select(x => x.File), file.Module);
                var setting = declared.Setting ?? file.Module + "." + declared.Name;

                if (names.AmbiguousTypes.FirstOrDefault(x => x.Written == named) is { } several)
                {
                    problems.Add(
                        (
                            index,
                            AmbiguousName.ToldOfType(
                                declared.Location,
                                declared.Name,
                                several.Written,
                                several.Modules
                            )
                        )
                    );

                    continue;
                }

                // Which of two bases the value has is told at the scalar (131), and nothing is judged by either.
                var isDisputed = named is not null && names.DisputedScalars.Contains(named);

                var refused =
                    taken.RefusalOfName(file, declared)
                    ?? (
                        isDisputed
                            ? null
                            : RefusalOfType(declared, type)
                                ?? taken.RefusalOfSetting(file, setting, type!)
                    );

                if (refused is null)
                {
                    var value = new SessionValueModel(
                        declared.Name,
                        isDisputed ? DisputedType(type) : type!,
                        setting,
                        file.FilePath
                    )
                    {
                        CSharp = names.CSharpOf(named),
                        Scalar = names.ScalarNamed(named)?.Name,
                        IsDisputed = isDisputed,
                    };

                    values.Add((file.Module, value));
                }
                else
                {
                    problems.Add((index, Problem(declared, refused)));
                }
            }
        }

        return (
            values.ToLookup(x => x.Module, x => x.Value),
            problems.ToLookup(x => x.File, x => x.Problem)
        );
    }

    private static DiagnosticInfo Problem(SessionDeclaration declared, string why) =>
        new(
            DiagnosticDescriptors.InvalidSessionValue,
            declared.Location,
            new EquatableArray<string>([declared.Name, why])
        );

    private static string? RefusalOfType(SessionDeclaration declared, string? type)
    {
        if (declared.IsOptional)
        {
            return "it takes no '?': a session holds every value it declares";
        }

        return type is not null && Types.Contains(type)
            ? null
            : $"'{declared.Type}' is not a type that a session holds; those are {string.Join(", ", Types)}";
    }

    // The base of the first file by its path, or a type of a session for the scalar of another module (131).
    private static string DisputedType(string? type) =>
        type is not null && Types.Contains(type) ? type : "String";

    // Through the aliases of the module.
    private static string? NameOf(string written, ModuleNames names) =>
        names.Resolve(written) switch
        {
            AliasMeaning.OfType alias => alias.Type,
            AliasMeaning.None => written,
            _ => null,
        };

    // Through the scalars of any file of the module.
    private static string? TypeOf(
        string? named,
        ModuleNames names,
        IEnumerable<SessionFile> files,
        string module
    )
    {
        // One of another module (049), or resolved from another file of this module, which the names of the file carry.
        if (names.ScalarNamed(named) is { } resolved)
        {
            return resolved.Base;
        }

        var scalar = files
            .Where(x => x.Module == module)
            .SelectMany(x => x.Scalars)
            .Where(x => x.Name == named)
            .Select(x => x.Base)
            .FirstOrDefault();

        return scalar is not null ? BaseOfScalar(scalar, names) : named;
    }

    /// <summary>The value type that the written base of a scalar stands for, which may be an alias.</summary>
    public static string BaseOfScalar(string written, ModuleNames names) =>
        names.Resolve(written) is AliasMeaning.OfType alias ? alias.Type : written;

    private static string FolderOf(string path)
    {
        var end = path.LastIndexOfAny(['/', '\\']);

        return end < 0 ? string.Empty : path.Substring(0, end).Replace('\\', '/');
    }

    // What the declarations judged so far have taken, which a later one may not take again.
    private sealed class TakenNames
    {
        private readonly Dictionary<string, List<(string Module, string Type)>> _settings = new(
            System.StringComparer.OrdinalIgnoreCase
        );

        private readonly HashSet<(string, string)> _names = new();
        private readonly HashSet<(string, string)> _properties = new();
        private readonly Dictionary<string, string> _folders = new(System.StringComparer.Ordinal);

        public string? RefusalOfName(SessionFile file, SessionDeclaration declared)
        {
            if (!_names.Add((file.Module, declared.Name)))
            {
                return "it is declared twice in its module";
            }

            if (!_properties.Add((file.Module, Naming.ToPascalCase(declared.Name))))
            {
                return "another session value of the module gives the same C# property";
            }

            var folder = FolderOf(file.FilePath);

            if (_folders.TryGetValue(file.Module, out var first) && first != folder)
            {
                return "the session values of a module stand in files of one folder, which names the namespace "
                    + "of their record";
            }

            _folders[file.Module] = folder;

            return null;
        }

        public string? RefusalOfSetting(SessionFile file, string setting, string type)
        {
            if (!Setting.IsMatch(setting))
            {
                return $"'{setting}' is not a setting of a database: two or more words of letters, digits, '_' "
                    + "and '$' joined by '.'";
            }

            if (!_settings.TryGetValue(setting, out var uses))
            {
                _settings[setting] = [(file.Module, type)];

                return null;
            }

            if (uses.Any(x => x.Module == file.Module))
            {
                return $"the setting '{setting}' is that of another session value of the module; the value of one "
                    + "would be what the other reads";
            }

            if (uses[0].Type != type)
            {
                return $"the setting '{setting}' is a '{uses[0].Type}' in the module '{uses[0].Module}', and one "
                    + "setting has one type";
            }

            uses.Add((file.Module, type));

            return null;
        }
    }
}
