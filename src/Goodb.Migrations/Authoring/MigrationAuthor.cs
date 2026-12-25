using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring;

/// <summary>
/// <c>goodb migration create</c> (specs/031): the next migration and its line of the lock, or what keeps them from being
/// written.
/// </summary>
internal sealed class MigrationAuthor
{
    private readonly MigrationDirectory _directory;

    public MigrationAuthor(MigrationDirectory directory) => _directory = directory;

    public AuthoringResult Create(MigrationRequest request)
    {
        var written = request.Sources.Select(x => x.NamingConvention).Distinct().ToList();

        return ConventionOf(written) is { } convention
            ? Create(request, convention)
            : Refused(Mismatch(ConventionProblem(written)));
    }

    private AuthoringResult Create(MigrationRequest request, NamingConvention convention)
    {
        var project = DeclaredSchema.Read(request.Sources, convention);
        var files = _directory.Read();
        var replayed = ReplayedDirectory.Read(files, convention);
        var number = replayed.Set.Files.Count + 1;
        var name = request.Name ?? $"migration_{MigrationFileName.Numbered(number)}";

        var problems = project
            .Diagnostics.Concat(replayed.Diagnostics)
            .Concat(NameProblems(name, number, replayed.Set))
            .ToList();

        if (problems.Any(AuthoringResult.IsError))
        {
            return new AuthoringResult(problems);
        }

        var text = TextOf(request, project, replayed, convention);

        if (text is null)
        {
            return new AuthoringResult(problems);
        }

        var fileName = MigrationFileName.Of(number, MigrationName.From(name)!.Value);

        return Write(files, new WrittenMigration(fileName, text), convention, problems);
    }

    private AuthoringResult Write(
        IReadOnlyList<MigrationDirectoryFile> files,
        WrittenMigration migration,
        NamingConvention convention,
        IReadOnlyList<DiagnosticInfo> warnings
    )
    {
        var oldLock = files
            .Where(x => MigrationDirectoryFile.IsLock(x.Path))
            .Select(x => x.Text)
            .FirstOrDefault();

        var lockText = LockText.WithLine(
            oldLock,
            convention,
            migration.FileName.Name,
            migration.Text
        );

        // What is written is read back first, and held to everything that the directory was held to.
        var after = ReplayedDirectory.Read(
            [
                .. files.Where(x => !MigrationDirectoryFile.IsLock(x.Path)),
                new MigrationDirectoryFile(migration.FileName.FileName, migration.Text),
                new MigrationDirectoryFile(MigrationLock.FileName, lockText),
            ],
            convention
        );

        var broken = after
            .Diagnostics.Where(x =>
                AuthoringResult.IsError(x) && x.Descriptor != DiagnosticDescriptors.UndecidedChange
            )
            .ToList();

        if (broken.Count > 0)
        {
            return new AuthoringResult(broken);
        }

        var path = _directory.Add(migration.FileName.FileName, migration.Text, lockText);

        return new AuthoringResult(warnings, path);
    }

    // Null when there is nothing to write.
    private static string? TextOf(
        MigrationRequest request,
        DeclaredSchema project,
        ReplayedDirectory replayed,
        NamingConvention convention
    )
    {
        if (request.IsEmpty)
        {
            // The module has to be one that the migrations give: without one the file is left empty.
            var modules = replayed.State.Modules;

            return modules.Count > 0 ? $"module {modules[0].ModuleName};\n" : string.Empty;
        }

        var plan = MigrationPlanner.Plan(
            replayed.State,
            SchemaShape.Of(project.Modules, convention),
            convention
        );

        return plan.Text.Length == 0 ? null : plan.Text;
    }

    // Without files of a schema there is no convention to disagree about.
    private static NamingConvention? ConventionOf(List<string> written) =>
        written switch
        {
            [] => NamingConvention.SnakeCase,
            [var one] => NamingConventions.FromWritten(one),
            _ => null,
        };

    private static string ConventionProblem(List<string> written) =>
        written.Count > 1
            ? "The schema files of the project are under more than one naming convention."
            : $"'{written[0]}' is not a naming convention of schema files, which is snake_case or verbatim.";

    private static IEnumerable<DiagnosticInfo> NameProblems(
        string name,
        int number,
        MigrationSet set
    )
    {
        if (MigrationName.From(name) is not { } valid)
        {
            yield return RepeatedName(
                $"'{name}' is not the name of a migration, which is of a-z, 0-9 and '_'."
            );

            yield break;
        }

        if (set.Files.FirstOrDefault(x => x.FileName.Name == valid) is { } taken)
        {
            yield return RepeatedName(
                $"{taken.FileName.Label} and {MigrationFileName.Numbered(number)}_{name} have one name. Give the new one another."
            );
        }
    }

    private static AuthoringResult Refused(DiagnosticInfo problem) => new([problem]);

    private static DiagnosticInfo RepeatedName(string message) =>
        new(
            DiagnosticDescriptors.RepeatedMigrationName,
            Location: null,
            new EquatableArray<string>([message])
        );

    private static DiagnosticInfo Mismatch(string message) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            Location: null,
            new EquatableArray<string>([message])
        );

    private sealed record WrittenMigration(MigrationFileName FileName, string Text);
}
