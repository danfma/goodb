using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Goodb.Providers.ConformanceTests;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.SourceGeneration.Tests.Agreement;

/// <summary>A project of the repository, in a folder of its own, with something broken in it.</summary>
internal sealed partial class DamagedProject
{
    private const string Schemas = "tests/Goodb.Language.Tests/Replay/Schemas";

    private DamagedProject(string folder, bool isVerbatim)
    {
        Folder = folder;
        IsVerbatim = isVerbatim;
    }

    public string Folder { get; }

    public bool IsVerbatim { get; }

    /// <summary>The files that the build gives to the generator, as they are on the disk.</summary>
    public IReadOnlyList<(string Path, string Text)> Files =>
        [.. PathsUnder(Folder).Select(x => (x, File.ReadAllText(x)))];

    /// <param name="source">A project of the repository, by its folder from the root.</param>
    public static DamagedProject Make(string source, string folder, Random chance)
    {
        var isVerbatim = chance.Next(8) == 0;
        var from = Path.Combine(RepositorySchemas.Root, source);

        foreach (var file in RepositorySchemas.FilesOf(source))
        {
            var to = Path.Combine(
                folder,
                Path.GetRelativePath(from, Path.Combine(RepositorySchemas.Root, file))
            );

            Save(to, File.ReadAllText(Path.Combine(RepositorySchemas.Root, file)));
        }

        var convention = isVerbatim
            ? "<GoodbNamingConvention>verbatim</GoodbNamingConvention>"
            : string.Empty;

        Save(
            Path.Combine(folder, "Project.csproj"),
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>{convention}</PropertyGroup></Project>"
        );

        AddMigrations(folder);

        for (var damage = chance.Next(1, 4); damage > 0; damage--)
        {
            Damage(folder, chance);
        }

        return new DamagedProject(folder, isVerbatim);
    }

    // The repository has no folder of migrations, but the tests of the replay have schemas written as such.
    private static void AddMigrations(string folder)
    {
        string[] sources = ["Goodb.Sample.Quickstart", "Goodb.FunctionalTests"];
        var lockFile = new StringBuilder("goodb-migrations 1 naming=snake_case\n");

        for (var number = 1; number <= sources.Length; number++)
        {
            var text = File.ReadAllText(
                Path.Combine(
                    RepositorySchemas.Root,
                    Schemas,
                    sources[number - 1] + MigrationFileName.Extension
                )
            );

            Save(
                Path.Combine(
                    folder,
                    "migrations",
                    $"{number:0000}_step_{number}{MigrationFileName.Extension}"
                ),
                text
            );

            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

            lockFile.Append(
                System.Globalization.CultureInfo.InvariantCulture,
                $"step_{number} sha256:{hash} 1\n"
            );
        }

        Save(Path.Combine(folder, "migrations", MigrationLock.FileName), lockFile.ToString());
    }

    private static void Damage(string folder, Random chance)
    {
        var paths = PathsUnder(folder);
        var path = paths[chance.Next(paths.Count)];
        var text = File.ReadAllText(path);
        var words = Word().Matches(text);

        if (words.Count == 0)
        {
            return;
        }

        var word = words[chance.Next(words.Count)];
        var other = words[chance.Next(words.Count)].Value;
        var before = text[..word.Index];
        var after = text[(word.Index + word.Length)..];

        var damaged = chance.Next(9) switch
        {
            0 => before + after,
            1 => before + word.Value + word.Value + after,
            2 => before + word.Value[..^1] + after,
            3 or 4 => before + other + after,
            5 => before,
            6 => WithoutLine(text, chance),
            7 => text + "\n" + File.ReadAllText(paths[chance.Next(paths.Count)]),
            _ => before + "é😀 " + word.Value + after,
        };

        Save(path, damaged);
    }

    private static string WithoutLine(string text, Random chance)
    {
        var lines = text.Split('\n').ToList();
        lines.RemoveAt(chance.Next(lines.Count));

        return string.Join('\n', lines);
    }

    private static List<string> PathsUnder(string folder) =>
        [
            .. Directory
                .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(x => !x.EndsWith(".csproj", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal),
        ];

    private static void Save(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [GeneratedRegex(@"\w+|[^\w\s]")]
    private static partial Regex Word();
}
