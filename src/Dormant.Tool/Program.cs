using ConsoleAppFramework;
using Dormant.Tool;

// Dormant CLI (Feature 014). Thin front-end over Dormant.Migrations.MigrationRunner. The current model
// snapshot is read from the generator-emitted SchemaSnapshotRegistry (registered at module init when the
// consumer's compiled schema is loaded); the DB connection comes from --connection or DORMANT_DB.
var app = ConsoleApp.Create();
app.Add("migration create", MigrationCommands.Create);
app.Add("migration apply", MigrationCommands.ApplyAsync);
app.Add("migration status", MigrationCommands.StatusAsync);
app.Add("migration dry-run", MigrationCommands.DryRun);
await app.RunAsync(args);
