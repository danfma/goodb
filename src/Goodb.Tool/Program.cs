using System;
using System.Linq;
using ConsoleAppFramework;
using Goodb.Tool.Authoring;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Deployment;
using Goodb.Tool.History;

// Goodb CLI: the commands of specs/031 over the engine of Goodb.Migrations. `create` and `status` read the schema of
// a compiled project (see CompiledSchema); a connection comes from --connection or GOODB_DB.
var commands = new[]
{
    "migration create",
    "migration apply",
    "migration status",
    "migration script",
    "migration rebase",
    "migration lock",
    "migration baseline",
    "migration mark",
};

if (!CommandWords.Recognizes(args, commands))
{
    await Console.Error.WriteLineAsync(
        $"Unknown command '{string.Join(' ', args)}'. The commands are: {string.Join(", ", commands)}. See --help."
    );

    return 1;
}

// 'mark --converted' names no migration, and the parser takes what stands first for it, an option too.
var given =
    args is ["migration", "mark", ['-', ..], ..] && args.Contains("--converted")
        ? ["migration", "mark", string.Empty, .. args[2..]]
        : args;

var app = ConsoleApp.Create();
app.UseFilter<ReportFailures>();
app.Add("migration create", AuthoringCommands.CreateAsync);
app.Add("migration rebase", AuthoringCommands.RebaseAsync);
app.Add("migration lock", AuthoringCommands.LockAsync);
app.Add("migration apply", DeploymentCommands.ApplyAsync);
app.Add("migration script", DeploymentCommands.ScriptAsync);
app.Add("migration status", HistoryCommands.StatusAsync);
app.Add("migration baseline", HistoryCommands.BaselineAsync);
app.Add("migration mark", HistoryCommands.MarkAsync);
await app.RunAsync(given);

return Environment.ExitCode;
