using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Presentation;

namespace Goodb.Tool.Folders;

/// <summary>A folder of migrations that was read, and whether anything was said of it.</summary>
internal sealed record FolderReading(ReadableDirectory Directory, bool HasProblems);

/// <summary>The folder of the migrations that a command works on.</summary>
internal sealed class MigrationsFolder
{
    private const string Default = "migrations";

    // What a file of an earlier syntax is refused with.
    private static readonly string[] RemovedForms = ["ORM105", "ORM655", "ORM656"];

    private MigrationsFolder(string path) => Path = path;

    /// <summary>As given, or relative to the current folder.</summary>
    public string Path { get; }

    public bool Exists => Directory.Exists(Path);

    public string Missing =>
        $"There is no folder of migrations '{System.IO.Path.GetFullPath(Path)}'. "
        + "Run from the folder that holds it, or name it with --migrations-dir.";

    /// <summary>The folder of <c>--migrations-dir</c>, or <c>migrations</c>.</summary>
    public static MigrationsFolder At(string? option) => new(option ?? Default);

    /// <summary>A folder that is not there holds no migration, which would pass for one that has nothing left.</summary>
    public MigrationsFolder RequireExisting() =>
        Exists ? this : throw new CommandFailedException(Missing);

    public AuthoredDirectory ForWriting() => new(Path);

    /// <summary>The migrations and the lock, read; what is wrong with them is said.</summary>
    /// <exception cref="CommandFailedException">Something is wrong with the files.</exception>
    public ReadableDirectory Read() => ReadWithProblems().Directory;

    /// <summary>
    /// The migrations and the lock, read; what is wrong with them is said, and whether anything was.
    /// </summary>
    /// <exception cref="CommandFailedException">Something is wrong with the files.</exception>
    public FolderReading ReadWithProblems(TargetDatabase? target = null)
    {
        var hasEarlier = WarnOfEarlierMigrations();
        var reading = ReadableDirectory.Read(Path, target);
        ProblemPresenter.Show(reading.Diagnostics);

        var directory =
            reading.Directory
            ?? throw new CommandFailedException(CannotBeRead(reading.Diagnostics));

        return new FolderReading(directory, hasEarlier || reading.Diagnostics.Count > 0);
    }

    // After an upgrade that removed a form, the errors say what to write, and not what to do with what was applied.
    private string CannotBeRead(IReadOnlyList<DiagnosticInfo> diagnostics)
    {
        var message = $"The migrations of '{Path}' cannot be read.";

        return diagnostics.Any(IsRemovedForm)
            ? message
                + Environment.NewLine
                + "If these files were written for an earlier version, convert them with "
                + "tooling/convert-annotations and run 'goodb migration lock'. On each database that applied a "
                + "converted one, from the last recorded migration back to the first converted one, run "
                + "'goodb migration mark <name> --forget' for every one, then 'goodb migration mark <name> --applied' "
                + "for each in the order of the files, with no 'apply' in between "
                + "(guide: Upgrading Syntax In Applied Migrations)."
            : message;
    }

    /// <summary>
    /// The JSON files that earlier versions wrote are not read, which would look like a folder without a migration.
    /// </summary>
    public bool WarnOfEarlierMigrations()
    {
        if (
            !Exists
            || !Directory.EnumerateFiles(Path, "*.json").Any()
            || Directory.EnumerateFiles(Path, "*.goml").Any()
        )
        {
            return false;
        }

        ProblemPresenter.Warn([
            $"'{Path}' holds JSON migrations of an earlier version, which are not read. See the guide "
                + "of migrations: a database that has them is taken over by 'migration baseline'.",
        ]);

        return true;
    }

    private static bool IsRemovedForm(DiagnosticInfo diagnostic) =>
        diagnostic.IsError
        && (
            RemovedForms.Contains(diagnostic.Descriptor.Id)
            || (
                diagnostic.Descriptor.Id == DiagnosticDescriptors.DataStatementDoesNotCompile.Id
                && (
                    diagnostic.Message.Contains("expects a key of type", StringComparison.Ordinal)
                    || diagnostic.Message.Contains("holds a key of ", StringComparison.Ordinal)
                )
            )
        );
}
