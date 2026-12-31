#:project ../../../tests/Goodb.Testing.PostgreSql/Goodb.Testing.PostgreSql.csproj
#:property PublishAot=false

// What the server of the tests costs before any test: its start, and 50 databases made and dropped, one after another
// and eight at a time. The engine is that of GOODB_TEST_POSTGRES, as in the tests. The settings are read back from the
// server, since what Testcontainers gives to it is not in the code of the tests.

using System.Diagnostics;
using Goodb.Testing.PostgreSql;
using Npgsql;

const int Databases = 50;
const int Together = 8;

var clock = Stopwatch.StartNew();
var connectionString = await PostgresServer.ConnectionStringAsync();
Write("start of the server, ms", clock.ElapsedMilliseconds);

clock.Restart();

for (var made = 0; made < Databases; made++)
{
    await MakeAndDropAsync();
}

Write($"{Databases} databases, one after another, ms", clock.ElapsedMilliseconds);

clock.Restart();

await Parallel.ForEachAsync(
    Enumerable.Range(0, Databases),
    new ParallelOptions { MaxDegreeOfParallelism = Together },
    async (_, _) => await MakeAndDropAsync()
);

Write($"{Databases} databases, {Together} at a time, ms", clock.ElapsedMilliseconds);

foreach (
    var setting in (string[])
        ["server_version", "fsync", "synchronous_commit", "full_page_writes", "data_directory"]
)
{
    Write(setting, await SettingAsync(setting));
}

await PostgresServer.StopAsync();

static void Write(string what, object value) => Console.WriteLine($"{what}\t{value}");

// As a test does: a database is there once something answers in it.
static async Task MakeAndDropAsync()
{
    await using var database = await PostgresDatabase.CreateAsync();
    await using var connection = new NpgsqlConnection(database.ConnectionString);
    await connection.OpenAsync();

    await using var command = new NpgsqlCommand(
        "CREATE TABLE one (id int PRIMARY KEY)",
        connection
    );

    await command.ExecuteNonQueryAsync();
}

async Task<string> SettingAsync(string name)
{
    try
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SHOW {name}", connection);

        return $"{await command.ExecuteScalarAsync()}";
    }
    catch (PostgresException refused)
    {
        return $"refused: {refused.MessageText}";
    }
}
