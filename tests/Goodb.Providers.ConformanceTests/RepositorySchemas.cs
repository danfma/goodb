using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Every schema of the repository, by the project that compiles it: the tables of one project make one database.
/// </summary>
internal static class RepositorySchemas
{
    /// <summary>This project, whose bindings are in the process already.</summary>
    public const string Conformance = "tests/Goodb.Providers.ConformanceTests";

    public static string Root { get; } = FindRoot();

    public static IReadOnlyList<string> Projects { get; } =
    [.. Files().Select(ProjectOf).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>The GoodbQL files of a project.</summary>
    public static IReadOnlyList<string> FilesOf(string project) =>
        [.. Files().Where(x => ProjectOf(x) == project)];

    public static DatabaseTables Lower(string project)
    {
        var modules = FilesOf(project)
            .Select(x =>
                SchemaReader.Read(
                    x,
                    File.ReadAllText(Path.Combine(Root, x)),
                    NamingConvention.SnakeCase
                )
                    is { IsValid: true } schema
                    ? schema
                    : throw new InvalidOperationException($"'{x}' is not a valid schema.")
            )
            .ToList();

        return DatabaseLowering.Lower(modules, NamingConvention.SnakeCase);
    }

    /// <summary>What creates the lowered tables in a database, in the order it has to run.</summary>
    public static IReadOnlyList<string> Statements(
        DatabaseTables database,
        ISqlDialectRenderer renderer
    ) =>
        [
            .. Rendered(database.Schemas, renderer),
            .. Rendered(database.Tables, renderer),
            .. Rendered(ForeignKeys(database), renderer),
        ];

    public static IEnumerable<AddForeignKeysStatement> ForeignKeys(DatabaseTables database) =>
        database
            .Tables.Where(x => x.ForeignKeys is { Count: > 0 })
            .Select(x => new AddForeignKeysStatement(x.Table, x.ForeignKeys!));

    /// <summary>The text of each statement that the dialect has one for.</summary>
    public static IEnumerable<string> Rendered(
        IEnumerable<SqlStatement> statements,
        ISqlDialectRenderer renderer
    ) => statements.Select(renderer.Render).Where(x => x.Length > 0);

    // Paths from the root, with '/'. Not what a build left, nor a checkout inside of this one.
    private static List<string> Files() =>
        Directory
            .EnumerateFiles(Root, "*.goql", SearchOption.AllDirectories)
            .Select(x => Path.GetRelativePath(Root, x).Replace('\\', '/'))
            .Where(x => !x.Split('/').Any(part => part is "bin" or "obj" || part.StartsWith('.')))
            .Order(StringComparer.Ordinal)
            .ToList();

    // The nearest folder above the file that holds a project; a file that no project compiles, as a fixture of the
    // grammar, is by itself in its folder.
    private static string ProjectOf(string file)
    {
        var folder = Path.GetDirectoryName(file)!;
        var candidate = folder;

        while (candidate is { Length: > 0 })
        {
            if (Directory.GetFiles(Path.Combine(Root, candidate), "*.csproj").Length > 0)
            {
                return candidate.Replace('\\', '/');
            }

            candidate = Path.GetDirectoryName(candidate);
        }

        return folder.Replace('\\', '/');
    }

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Goodb.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName
            ?? throw new InvalidOperationException("The repository is not above the tests.");
    }
}
