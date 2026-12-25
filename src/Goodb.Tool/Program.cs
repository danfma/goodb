using System;
using System.Collections.Generic;
using ConsoleAppFramework;
using Goodb.Tool;
using Goodb.Tool.CommandLine;

// Goodb CLI (Feature 014). Thin front-end over Goodb.Migrations.MigrationRunner. `create` and `status` read the
// schema of a compiled project (see CompiledSchema); the DB connection comes from --connection or GOODB_DB.
var commands = new[]
{
    "migration create",
    "migration apply",
    "migration baseline",
    "migration status",
    "migration dry-run",
};

if (!CommandWords.Recognizes(args, commands))
{
    await Console.Error.WriteLineAsync(
        $"Unknown command '{string.Join(' ', args)}'. The commands are: {string.Join(", ", commands)}. See --help."
    );

    return 1;
}

ConsoleApp.LogError = static message => Console.Error.WriteLine(message);

var app = ConsoleApp.Create();
app.UseFilter<ReportFailures>();
app.Add("migration create", MigrationCommands.CreateAsync);
app.Add("migration apply", MigrationCommands.ApplyAsync);
app.Add("migration baseline", MigrationCommands.BaselineAsync);
app.Add("migration status", MigrationCommands.StatusAsync);
app.Add("migration dry-run", MigrationCommands.DryRun);
await app.RunAsync(args);

return Environment.ExitCode;
