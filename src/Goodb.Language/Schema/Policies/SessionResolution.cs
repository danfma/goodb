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
/// <param name="Scalars">Its scalars: the name and the base as written.</param>
internal sealed record SessionFile(
    string FilePath,
    string Module,
    IReadOnlyList<SessionDeclaration> Declarations,
    IReadOnlyList<(string Name, string Base)> Scalars
);

/// <summary>
/// The session values of every module (041), and what is wrong with them. Two that name one setting are refused, since
/// the value of one would be what the other reads.
/// </summary>
internal static class SessionResolution
{
    private static readonly Regex Setting = new(
        @"^[A-Za-z_][A-Za-z0-9_$]*(\.[A-Za-z_][A-Za-z0-9_$]*)+\z",
        RegexOptions.CultureInvariant
    );

    private static readonly string[] Types =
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
        var settings = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<(string, string)>();
        var properties = new HashSet<(string, string)>();
        var folders = new Dictionary<string, string>(System.StringComparer.Ordinal);

        // In the order of the paths, so that which of two is told does not depend on the order given.
        var ordered = files
            .Select((File, Index) => (File, Index))
            .OrderBy(x => x.File.FilePath, System.StringComparer.Ordinal);

        foreach (var (file, index) in ordered)
        {
            foreach (var declared in file.Declarations)
            {
                void Refuse(string why) =>
                    problems.Add(
                        (
                            index,
                            new DiagnosticInfo(
                                DiagnosticDescriptors.InvalidSessionValue,
                                declared.Location,
                                new EquatableArray<string>([declared.Name, why])
                            )
                        )
                    );

                if (!names.Add((file.Module, declared.Name)))
                {
                    Refuse("it is declared twice in its module");

                    continue;
                }

                if (!properties.Add((file.Module, Naming.ToPascalCase(declared.Name))))
                {
                    Refuse("another session value of the module gives the same C# property");

                    continue;
                }

                var folder = FolderOf(file.FilePath);

                if (folders.TryGetValue(file.Module, out var first) && first != folder)
                {
                    Refuse(
                        "the session values of a module stand in files of one folder, which names the namespace "
                            + "of their record"
                    );

                    continue;
                }

                folders[file.Module] = folder;

                if (declared.IsOptional)
                {
                    Refuse("it takes no '?': a session holds every value it declares");

                    continue;
                }

                var type = TypeOf(declared.Type, namesOf(index), files, file.Module);

                if (type is null || !Types.Contains(type))
                {
                    Refuse(
                        $"'{declared.Type}' is not a type that a session holds; those are {string.Join(", ", Types)}"
                    );

                    continue;
                }

                var setting = declared.Setting ?? file.Module + "." + declared.Name;

                if (!Setting.IsMatch(setting))
                {
                    Refuse(
                        $"'{setting}' is not a setting of a database: two or more words of letters, digits, '_' "
                            + "and '$' joined by '.'"
                    );

                    continue;
                }

                if (!settings.Add(setting))
                {
                    Refuse(
                        $"the setting '{setting}' is that of another session value; the value of one would be what "
                            + "the other reads"
                    );

                    continue;
                }

                values.Add(
                    (
                        file.Module,
                        new SessionValueModel(declared.Name, type, setting, file.FilePath)
                    )
                );
            }
        }

        return (
            values.ToLookup(x => x.Module, x => x.Value),
            problems.ToLookup(x => x.File, x => x.Problem)
        );
    }

    // Through the aliases of the module, then the scalars of any of its files.
    private static string? TypeOf(
        string written,
        ModuleNames names,
        IReadOnlyList<SessionFile> files,
        string module
    )
    {
        var resolved = names.Resolve(written) switch
        {
            AliasMeaning.OfType alias => alias.Type,
            AliasMeaning.None => written,
            _ => null,
        };

        var scalar = files
            .Where(x => x.Module == module)
            .SelectMany(x => x.Scalars)
            .Where(x => x.Name == resolved)
            .Select(x => x.Base)
            .FirstOrDefault();

        return scalar is null ? resolved
            : names.Resolve(scalar) is AliasMeaning.OfType of ? of.Type
            : scalar;
    }

    private static string FolderOf(string path)
    {
        var end = path.LastIndexOfAny(['/', '\\']);

        return end < 0 ? string.Empty : path.Substring(0, end).Replace('\\', '/');
    }
}
