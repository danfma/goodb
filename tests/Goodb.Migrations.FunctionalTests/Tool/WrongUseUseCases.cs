using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>Every wrong use ends with an exit code that is not 0 and says why on standard error.</summary>
[NotInParallel]
public sealed class WrongUseUseCases
{
    // Nothing listens there, and no case below gets as far as connecting except the one that says so.
    private const string Unreachable = "Host=localhost;Port=1;Username=a;Password=b;Database=c";

    [Test]
    [Arguments("bogus", "Unknown command")]
    [Arguments("migration", "Unknown command")]
    [Arguments("migration bogus", "Unknown command")]
    [Arguments("--bogus", "Unknown command")]
    [Arguments("migration create --bogus 1", "--bogus")]
    [Arguments("migration create extra", "extra")]
    [Arguments("migration create", "no project file")]
    [Arguments("migration create --project nowhere", "nowhere")]
    [Arguments("migration status --project nowhere -c x=y", "nowhere")]
    [Arguments("migration apply", "GOODB_DB")]
    [Arguments("migration baseline", "GOODB_DB")]
    [Arguments("migration mark 1 --applied", "GOODB_DB")]
    [Arguments("migration mark 1 -c " + Unreachable, "--applied and --forget")]
    [Arguments("migration mark 1 --applied --forget -c " + Unreachable, "--applied and --forget")]
    [Arguments("migration mark --applied -c " + Unreachable, "migration")]
    [Arguments("migration apply --bogus -c " + Unreachable, "--bogus")]
    [Arguments("migration apply -c " + Unreachable, "migrations")]
    [Arguments("migration baseline -c " + Unreachable, "migrations")]
    [Arguments("migration status -c " + Unreachable, "migrations")]
    [Arguments("migration script --provider sqlite", "migrations")]
    [Arguments("migration script --provider sqlite --migrations-dir elsewhere", "elsewhere")]
    [Arguments("migration script", "--provider")]
    [Arguments("migration script --provider oracle", "oracle")]
    [Arguments("migration rebase", "migrations")]
    [Arguments("migration lock", "migrations")]
    [Arguments("migration dry-run", "Unknown command")]
    public async Task In_a_folder_without_project_or_migrations(string commandLine, string said)
    {
        using var solution = new UserSolution();

        // A connection string holds no space, so each word is one argument.
        var run = await solution.GoodbAsync(".", commandLine.Split(' '));

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains(said).Because(run.Transcript);
    }

    [Test]
    [Arguments("")]
    [Arguments("--help")]
    [Arguments("migration --help")]
    [Arguments("migration create --help")]
    public async Task Asking_for_help_is_not_a_wrong_use(string commandLine)
    {
        using var solution = new UserSolution();

        var run = await solution.GoodbAsync(
            ".",
            commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        );

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Output).Contains("Usage:");
    }

    [Test]
    [Arguments("ORM105", "create entity E { @primary id: Int }\n")]
    [Arguments("ORM655", "create entity E { id: Int @primary name: String }\n")]
    [Arguments("ORM656", "create entity E { id: Int @primary, name: String }\n")]
    [Arguments(
        "ORM239",
        "create entity P { id: Int @primary }\ncreate entity T { id: Int @primary; p: P }\ninsert T t { t.id = 1; t.p = 1 }\n"
    )]
    [Arguments(
        "ORM239",
        "create entity P { id: Int @primary }\ncreate entity T { id: Int @primary; p: P }\ndelete T t where t.p == 1\n"
    )]
    [Arguments(
        "ORM239",
        "create entity P { id: Int @primary }\ncreate entity T { id: Int @primary; p: P }\ndelete T t where t.p > 1\n"
    )]
    public async Task A_migration_in_a_removed_form_says_how_to_go_on(string code, string entity)
    {
        var run = await StatusOfAsync("create module m\n" + entity);

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains(code).Because(run.Transcript);
        await Assert.That(run.Error).Contains("cannot be read.").Because(run.Transcript);
        await Assert
            .That(run.Error)
            .Contains("tooling/convert-annotations")
            .Because(run.Transcript);
        await Assert.That(run.Error).Contains("goodb migration lock").Because(run.Transcript);
        await Assert.That(run.Error).Contains("mark <name> --forget").Because(run.Transcript);
        await Assert.That(run.Error).Contains("mark <name> --applied").Because(run.Transcript);
        await Assert
            .That(run.Error)
            .Contains("from the last recorded migration back to the first converted one")
            .Because(run.Transcript);
        await Assert.That(run.Error).Contains("in the order of the files").Because(run.Transcript);
        await Assert.That(run.Error).Contains("with no 'apply' in between").Because(run.Transcript);
        await Assert
            .That(run.Error)
            .Contains("Upgrading Syntax In Applied Migrations")
            .Because(run.Transcript);
    }

    [Test]
    public async Task A_migration_with_another_syntax_error_is_only_said_to_be_unreadable()
    {
        var run = await StatusOfAsync("create module m\ncreate entity E { id: }\n");

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains("cannot be read.").Because(run.Transcript);
        await Assert.That(run.Error).DoesNotContain("convert-annotations").Because(run.Transcript);
    }

    private static async Task<ProcessRun> StatusOfAsync(string migration)
    {
        using var solution = new UserSolution();
        solution.Write("migrations/0001_init.goml", migration);
        solution.Write("migrations/migrations.lock", Locked("init", migration));

        return await solution.GoodbAsync(".", "migration", "status");
    }

    [Test]
    public async Task A_database_that_cannot_be_reached_and_a_file_that_cannot_be_read()
    {
        using var solution = new UserSolution();
        solution.Write("migrations/0001_init.goml", "create module m\n");
        solution.Write("migrations/migrations.lock", Locked("init", "create module m\n"));

        var unreachable = await solution.GoodbAsync(".", "migration", "apply", "-c", Unreachable);
        await Assert.That(unreachable.ExitCode).IsEqualTo(1).Because(unreachable.Transcript);
        await Assert.That(unreachable.Error).Contains("Failed to connect");
        await Assert.That(unreachable.Error).DoesNotContain("   at ");

        solution.Write("migrations/0001_init.goml", "{}");
        var unreadable = await solution.GoodbAsync(
            ".",
            "migration",
            "script",
            "--provider",
            "sqlite"
        );
        await Assert.That(unreadable.ExitCode).IsEqualTo(1).Because(unreadable.Transcript);

        await Assert
            .That(unreadable.Error)
            .Contains("migrations/0001_init.goml(1,1): error ORM230")
            .Because(unreadable.Transcript);
    }

    [Test]
    public async Task JSON_migrations_of_an_earlier_version_are_told_apart_from_none()
    {
        using var solution = new UserSolution();
        solution.Write("migrations/0001_init.json", "{}");

        var run = await solution.GoodbAsync(".", "migration", "script", "--provider", "sqlite");

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Transcript);
        await Assert
            .That(run.Error)
            .Contains("JSON migrations")
            .And.Contains("There is no migration.");
    }

    // 'create' writes a whole first migration there, which a database that the JSON files made would refuse.
    [Test]
    public async Task Create_tells_of_the_JSON_migrations_beside_what_it_writes()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", "module shop\n\nentity Customer {\n  id: Int @primary\n}\n");
        solution.Write("App/migrations/0001_init.json", "{}");

        var run = await solution.GoodbAsync("App", "migration", "create", "--name", "init");

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains("JSON migrations").Because(run.Transcript);
    }

    // Such an assembly would otherwise leave its entities out, and 'create' would write that they are gone.
    [Test]
    public async Task A_build_that_registers_tables_without_the_text_of_its_files_is_refused()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", schema: null);

        solution.Write(
            "App/EarlierBuild.cs",
            """
            using System.Runtime.CompilerServices;
            using Goodb.Abstractions.Migrations;

            internal static class EarlierBuild
            {
                [ModuleInitializer]
                internal static void Register() =>
                    SchemaSnapshotRegistry.Register(new(1, ["app"], [new TableSnapshot("app", "t", [], [])]));
            }
            """
        );

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Transcript);
        await Assert.That(run.Error).Contains("do not carry the text").Because(run.Transcript);
    }

    // Never the default branch for a text that names none.
    [Test]
    [Arguments("")]
    [Arguments(" ")]
    public async Task A_text_that_names_no_branch_is_refused(string onto)
    {
        using var solution = new UserSolution();
        solution.Write("migrations/0001_init.goml", "create module m\n");

        var run = await solution.GoodbAsync(".", "migration", "rebase", "--onto", onto);

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Transcript);
        await Assert.That(run.Error).Contains("is not the name of a branch");
    }

    private static string Locked(string name, string text) =>
        "goodb-migrations 1 naming=snake_case\n"
        + $"{name} sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))} 1\n";

    [Test]
    public async Task Several_projects_are_listed()
    {
        using var solution = new UserSolution();
        solution.Write("First.csproj", "<Project />");
        solution.Write("Second.csproj", "<Project />");

        var run = await solution.GoodbAsync(".", "migration", "create");

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains("First.csproj");
        await Assert.That(run.Error).Contains("Second.csproj");
    }

    [Test]
    public async Task A_build_that_fails_shows_its_errors()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        solution.Write("App/Broken.cs", "this is not C#");

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Transcript);
        await Assert.That(run.Error).Contains("error CS");
        await Assert.That(Directory.Exists(solution.PathOf("App", "migrations"))).IsFalse();
    }

    [Test]
    public async Task A_project_without_a_Goodb_schema()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", schema: null);

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains("has no Goodb schema");
    }

    [Test]
    public async Task An_initializer_that_throws_is_named_by_what_it_threw()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);

        solution.Write(
            "App/Startup.cs",
            """
            internal static class Startup
            {
                [System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Run() => throw new NullReferenceException();
            }
            """
        );

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Transcript);
        await Assert.That(run.Error).Contains("NullReferenceException");
    }

    [Test]
    [Arguments("net48")]
    [Arguments("net99.0")]
    public async Task A_framework_that_the_tool_cannot_load(string framework)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks, framework: framework);

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains("cannot load");
    }

    // Another prerelease of the tool's own version has the same numbers in its assembly.
    [Test]
    [Arguments("9.0.0")]
    [Arguments("0.1.0-preview.999")]
    public async Task A_project_built_against_another_Goodb_Abstractions(string version)
    {
        using var solution = await UsingAbstractionsOfAsync($"<Version>{version}</Version>");

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains($"Goodb.Abstractions {version},");
        await Assert.That(run.Error).Contains($"this tool has {ReleaseOfTheRepository()}.");
    }

    [Test]
    public async Task A_build_of_the_same_version_from_another_commit_is_taken()
    {
        using var solution = await UsingAbstractionsOfAsync(
            $"<Version>{ReleaseOfTheRepository()}</Version>"
                + "<SourceRevisionId>0000000000000000000000000000000000000000</SourceRevisionId>"
        );

        var run = await solution.GoodbAsync("App", "migration", "create");

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);
    }

    // What no migration can do by itself is written as 'declare' with a 'todo', which nothing runs.
    [Test]
    public async Task A_change_that_cannot_be_generated_is_left_to_be_written()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var first = await solution.GoodbAsync("App", "migration", "create");
        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Transcript);

        solution.Write(
            "App/schema/app.goql",
            UserSolution.Tasks.Replace("title: String", "title: Int", StringComparison.Ordinal)
        );

        var run = await solution.GoodbAsync("App", "migration", "create", "--name", "retype");

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);
        await Assert.That(run.Error).Contains("ORM237").And.Contains("0002_retype.goml");

        await Assert
            .That(
                await File.ReadAllTextAsync(
                    solution.PathOf("App", "migrations", "0002_retype.goml")
                )
            )
            .Contains("declare {")
            .And.Contains("title: Int");
    }

    // A project that refers to a copy of Goodb.Abstractions built with these properties.
    private static async Task<UserSolution> UsingAbstractionsOfAsync(string properties)
    {
        var solution = new UserSolution();
        var sources = Path.GetDirectoryName(Repository.Source("Goodb.Abstractions"))!;

        foreach (var file in Directory.EnumerateFiles(sources, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sources, file);

            if (!relative.StartsWith("obj", StringComparison.Ordinal))
            {
                solution.Write($"Goodb.Abstractions/{relative}", await File.ReadAllTextAsync(file));
            }
        }

        solution.Write(
            "Goodb.Abstractions/Goodb.Abstractions.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                {properties}
              </PropertyGroup>
            </Project>
            """
        );

        solution.AddProject(
            "App",
            UserSolution.Tasks,
            abstractions: "../Goodb.Abstractions/Goodb.Abstractions.csproj"
        );

        return solution;
    }

    private static string ReleaseOfTheRepository() =>
        typeof(SchemaSnapshotRegistry)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];
}
