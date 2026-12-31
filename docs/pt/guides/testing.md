# Testando contra um PostgreSQL real

Um servidor PostgreSQL no Docker e um banco para cada teste, copiado de um template. Os testes rodam em paralelo, não compartilham linhas e rodam no banco de produção.

- [Antes de tudo, a role](#antes-de-tudo-a-role)
- [O servidor](#o-servidor)
- [Um banco para cada teste](#um-banco-para-cada-teste)
- [O caminho mais leve: uma transação para cada teste](#o-caminho-mais-leve-uma-transação-para-cada-teste)
- [CI](#ci)
- [Testcontainers](#testcontainers)
- [SQLite](#sqlite)

## Antes de tudo, a role

**O PostgreSQL deixa um superusuário, uma role com `BYPASSRLS` e o dono de uma tabela passarem por cima de qualquer [policy](multi-tenancy.md), em silêncio.** Um teste de isolamento que roda como um deles vê as linhas de todos os tenants, ou passa sem provar nada. Portanto:

- crie os bancos e as tabelas como superusuário;
- execute a aplicação, nos testes como em produção, como uma role que não seja nenhum dos três.

O que o Goodb faz a respeito:

- Uma migration ou o `EnsureCreatedAsync` escreve `ENABLE ROW LEVEL SECURITY` e **não** `FORCE ROW LEVEL SECURITY`: o dono de uma tabela não é contido pela policy dela. Aqui o dono é o superusuário que a criou, e a aplicação não é dona de nada.
- Uma sessão do Goodb **recusa** uma role dessas no primeiro uso de uma entidade com policy (`InvalidOperationException`, "is not held by the policy"), a menos que `DangerouslyAllowRoleThatBypassesPolicies` esteja definido. Então não o defina nos testes.
- Essa recusa é só das sessões do Goodb. Um SQL seu, outra biblioteca de acesso a dados e o `psql` não passam por essa verificação: ali o silêncio é completo.

`TestDatabases`, abaixo, cria a role `test_application` e entrega a cada teste uma `ConnectionString` para ela. O teste de que uma policy funciona é então dois tenants, cada um vendo as próprias linhas. Ele está em [os testes](#os-testes).

## O servidor

`compose.yaml`:

```yaml
name: test-postgres

services:
  postgres:
    image: postgres:17-alpine
    # Nothing is written to be kept. FOR TESTS ONLY: a server with these settings loses data.
    command: postgres -c fsync=off -c synchronous_commit=off -c full_page_writes=off -c max_connections=200
    environment:
      POSTGRES_PASSWORD: postgres
    tmpfs:
      - /var/lib/postgresql/data
    ports:
      - "127.0.0.1:54329:5432"
    healthcheck:
      # Over TCP: while the image sets itself up, its server answers on the socket only.
      test: ["CMD", "pg_isready", "-h", "127.0.0.1", "-U", "postgres"]
      interval: 2s
      timeout: 3s
      retries: 30
      start_period: 30s
      start_interval: 200ms
```

```sh
docker compose up --wait     # returns when the server takes connections
docker compose down          # and it is all gone
```

**Essas configurações perdem dados.** `fsync=off`, `synchronous_commit=off`, `full_page_writes=off` e um diretório de dados em memória (`tmpfs`) são adequados para um servidor cujos bancos podem todos ser perdidos, e para nenhum outro. A porta é própria, para não colidir com um PostgreSQL que você já executa, e está vinculada a esta máquina, já que a senha não é segredo. A partir do PostgreSQL 18 a imagem guarda os dados em `/var/lib/postgresql`: monte o `tmpfs` ali.

Medido com `postgres:17-alpine` e um template de 40 tabelas, cada uma com uma chave primária e mais um índice, em uma máquina virtual com 4 núcleos Arm Neoverse-V2 e 8 GB (Docker 29.10):

| | Como acima | Com as configurações da imagem, em disco |
| --- | --- | --- |
| Servidor aceita conexões após `docker compose up` | 1,0 a 1,2 s | 1,6 a 2,4 s |
| `CREATE DATABASE … TEMPLATE`, um de cada vez (mediana) | 15 ms | 28 a 260 ms |
| O mesmo, oito de cada vez, por banco | 13 a 15 ms | 70 a 340 ms |

Com os dados em disco, o que um banco custa é o que o disco custa, e aqui isso variou dez vezes de uma execução para outra.

## Um banco para cada teste

O projeto deste guia mantém um schema e os testes dele juntos; no seu, o schema está na aplicação. Instale os pacotes do Goodb como mostram os [primeiros passos](../getting-started.md) e depois:

```sh
dotnet new console -f net10.0 -o MyApp.Tests
cd MyApp.Tests
rm Program.cs
dotnet add package Goodb.Provider.PostgreSql --prerelease
dotnet add package TUnit --version 1.45.29
```

`notebook.goql`, um schema com uma policy:

```goql
module notebook

session tenant_id: Uuid

entity Note {
  id: Uuid @primary
  tenant_id: Uuid
  body: String

  rules {
    postgres::policy(tenant_id == session::tenant_id)
  }
}

mutation add_note(id: Uuid, body: String) {
  insert Note n {
    n.id = id
    n.tenant_id = session::tenant_id
    n.body = body
  }
}

query notes() {
  from n in Note
  order by n.body
  select n
}
```

`TestDatabases.cs`, para copiar. Ele precisa do Npgsql, que vem com o provider:

```cs
using System.Globalization;
using Npgsql;

namespace MyApp.Tests;

/// <summary>
/// The databases of one run of the tests, in a PostgreSQL server that is used for nothing else. The schema is made once,
/// in a template, and each test takes a copy of it, which is dropped when the test ends.
/// </summary>
public sealed class TestDatabases : IAsyncDisposable
{
    /// <summary>The role that the application connects with: no superuser, no <c>BYPASSRLS</c>, owner of nothing.</summary>
    public const string ApplicationRole = "test_application";

    private const string ApplicationPassword = "test_application";

    // Of each pool, one for each connection string and data source, so that many stay under 'max_connections'.
    private const int PoolSize = 5;

    // Roles belong to the server: another run may create this one at the same moment.
    private const string CreateRole = $"""
        DO $$ BEGIN
          CREATE ROLE {ApplicationRole} LOGIN PASSWORD '{ApplicationPassword}' NOSUPERUSER NOBYPASSRLS;
        EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
        END $$
        """;

    // What the application may do. Grants are in the database, so each copy of the template has them.
    private const string Grant = $"""
        DO $$
        DECLARE name text;
        BEGIN
          FOR name IN SELECT nspname FROM pg_namespace
            WHERE nspname !~ '^pg_' AND nspname NOT IN ('information_schema', 'goodb')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO {ApplicationRole}', name);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO {ApplicationRole}', name);
            EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {ApplicationRole}', name);
          END LOOP;
        END $$
        """;

    private readonly NpgsqlConnection _run;
    private readonly NpgsqlDataSource _server;
    private readonly string _serverConnectionString;
    private readonly long _key;
    private readonly string _prefix;
    private int _copies;

    private TestDatabases(NpgsqlConnection run, NpgsqlConnectionStringBuilder server, long key)
    {
        _run = run;
        _server = NpgsqlDataSource.Create(server.ConnectionString);
        _serverConnectionString = server.ConnectionString;
        _key = key;
        _prefix = PrefixOf(key);
    }

    private string Template => _prefix + "template";

    /// <summary>
    /// Drops what runs that were killed have left, and makes the template.
    /// </summary>
    /// <param name="serverConnectionString">A superuser of the server.</param>
    /// <param name="createSchema">Makes the tables in the database of the connection string that it is given.</param>
    public static async Task<TestDatabases> StartAsync(
        string serverConnectionString,
        Func<string, Task> createSchema
    )
    {
        var server = new NpgsqlConnectionStringBuilder(serverConnectionString)
        {
            Database = "postgres",
            MaxPoolSize = PoolSize,
            Timeout = 60,
        };

        // Not of a pool: it holds the lock of this run, which the server frees when the process dies. It is kept alive,
        // so that nothing ends it for being idle while the tests run.
        var run = new NpgsqlConnectionStringBuilder(server.ConnectionString)
        {
            Pooling = false,
            KeepAlive = 10,
        };

        var databases = new TestDatabases(
            new NpgsqlConnection(run.ConnectionString),
            server,
            Random.Shared.NextInt64()
        );

        try
        {
            await databases.HoldLockAsync();
            await databases.DropLeftBehindAsync();
            await databases.CreateTemplateAsync(createSchema);
        }
        catch
        {
            // Only the connections: the next run drops what is left, and the failure stays the one that is thrown.
            await databases.CloseAsync();
            throw;
        }

        return databases;
    }

    /// <summary>A copy of the template, for one test.</summary>
    public async Task<TestDatabase> CreateAsync()
    {
        var name =
            _prefix + Interlocked.Increment(ref _copies).ToString(CultureInfo.InvariantCulture);

        await ExecuteAsync($"CREATE DATABASE {name} TEMPLATE {Template}");

        var owner = new NpgsqlConnectionStringBuilder(_serverConnectionString) { Database = name };

        var application = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = ApplicationRole,
            Password = ApplicationPassword,
        };

        return new TestDatabase(this, name, application.ConnectionString, owner.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await DropAsync(_prefix);
        }
        finally
        {
            await CloseAsync();
        }
    }

    internal Task DropDatabaseAsync(string name) =>
        ExecuteAsync($"DROP DATABASE IF EXISTS {name} WITH (FORCE)");

    private async Task CloseAsync()
    {
        try
        {
            await _server.DisposeAsync();
        }
        finally
        {
            await _run.DisposeAsync();
        }
    }

    private async Task HoldLockAsync()
    {
        await _run.OpenAsync();
        await CallLockAsync("pg_advisory_lock", _key);
    }

    private async Task CreateTemplateAsync(Func<string, Task> createSchema)
    {
        await ExecuteAsync(CreateRole);
        await RequireHeldByPoliciesAsync();
        await ExecuteAsync($"CREATE DATABASE {Template}");

        var template = new NpgsqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = Template,
        }.ConnectionString;

        await createSchema(template);

        await using (var grants = NpgsqlDataSource.Create(template))
        {
            await using var grant = grants.CreateCommand(Grant);
            await grant.ExecuteNonQueryAsync();
        }

        // PostgreSQL copies no database that somebody is connected to, and a pool keeps connections.
        await ExecuteAsync($"ALTER DATABASE {Template} WITH ALLOW_CONNECTIONS false");

        await ExecuteAsync(
            $"SELECT pg_terminate_backend(pid, 5000) FROM pg_stat_activity WHERE datname = '{Template}'"
        );
    }

    // A role of this name may have been there before, made by somebody else.
    private async Task RequireHeldByPoliciesAsync()
    {
        await using var command = _server.CreateCommand(
            $"SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = '{ApplicationRole}'"
        );

        if (await command.ExecuteScalarAsync() is true)
        {
            throw new InvalidOperationException(
                $"The role {ApplicationRole} is a superuser or has BYPASSRLS: no policy would hold it."
            );
        }
    }

    // A run holds the lock of its number while it lives: a lock that can be taken is that of a run that died.
    private async Task DropLeftBehindAsync()
    {
        var keys = new List<long>();

        await using (
            var command = _server.CreateCommand(
                "SELECT DISTINCT substr(datname, 8, 16) FROM pg_database WHERE datname ~ '^testdb_[0-9a-f]{16}_'"
            )
        )
        {
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                var key = long.Parse(
                    reader.GetString(0),
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture
                );

                keys.Add(key);
            }
        }

        foreach (var key in keys)
        {
            // A lock is taken again by the connection that holds it, so this run is left out.
            if (key != _key && await CallLockAsync("pg_try_advisory_lock", key) is true)
            {
                await DropAsync(PrefixOf(key));
                await CallLockAsync("pg_advisory_unlock", key);
            }
        }
    }

    private async Task DropAsync(string prefix)
    {
        var names = new List<string>();

        await using (
            var command = _server.CreateCommand(
                $"SELECT datname FROM pg_database WHERE starts_with(datname, '{prefix}')"
            )
        )
        {
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names)
        {
            await DropDatabaseAsync(name);
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = _server.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> CallLockAsync(string function, long key)
    {
        await using var command = new NpgsqlCommand($"SELECT {function}($1)", _run);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = key });

        return await command.ExecuteScalarAsync();
    }

    private static string PrefixOf(long key) =>
        string.Create(CultureInfo.InvariantCulture, $"testdb_{key:x16}_");
}

/// <summary>The database of one test.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly TestDatabases _databases;
    private readonly string _name;

    internal TestDatabase(
        TestDatabases databases,
        string name,
        string connectionString,
        string ownerConnectionString
    )
    {
        _databases = databases;
        _name = name;
        ConnectionString = connectionString;
        OwnerConnectionString = ownerConnectionString;
    }

    /// <summary>For the application under test: the policies of the schema hold it.</summary>
    public string ConnectionString { get; }

    /// <summary>A superuser, to arrange and to look at what the policies would hide.</summary>
    public string OwnerConnectionString { get; }

    public async ValueTask DisposeAsync()
    {
        // What the pools hold of a database that is gone stays open on this side, and adds up over many tests.
        foreach (var connectionString in new[] { ConnectionString, OwnerConnectionString })
        {
            await using var connection = new NpgsqlConnection(connectionString);
            NpgsqlConnection.ClearPool(connection);
        }

        await _databases.DropDatabaseAsync(_name);
    }
}
```

O que ele faz, e por quê:

- **O template** é criado uma vez para cada execução dos testes, então nunca é o de um schema antigo. O PostgreSQL se recusa a copiar um banco ao qual alguém está conectado, e um pool mantém conexões depois que o trabalho termina: o template não aceita nenhuma conexão nova, e as abertas são encerradas.
- **Duas execuções ao mesmo tempo**, como dois projetos de teste de um mesmo `dotnet test`, têm cada uma o próprio número nos nomes dos bancos e o próprio template.
- **Uma execução que foi morta** deixa os bancos dela. Cada execução mantém um advisory lock do seu número enquanto vive, que o servidor libera quando o processo morre; a próxima execução apaga os bancos de cada número cujo lock está livre. O lock é o de uma conexão: um teste que encerra todas as conexões do servidor (`pg_terminate_backend` sobre todo o `pg_stat_activity`) o libera, e outra execução então a considera morta.
- **Conexões**: o Npgsql tem um pool para cada connection string e cada data source, aqui de no máximo 5, contra o `max_connections` do servidor. Um teste que alcança o banco por uma factory mantém no máximo 5; um que usa também a `OwnerConnectionString`, ou uma segunda factory, mais 5 para cada. Com 200 há espaço para cerca de 38 pools cheios. Se você vir `too many clients already`, limite os testes que rodam ao mesmo tempo (`--maximum-parallel-tests` no TUnit).
- **Roles pertencem ao servidor**, não a um banco, então a role é criada uma vez e duas execuções podem tentar ao mesmo tempo. Uma policy com `to:` nomeia uma role que precisa existir: crie a sua em `createSchema`, da mesma forma.
- **Os grants** são os de uma aplicação que lê e grava todas as tabelas. Onde a produção concede menos, coloque os seus `GRANT`s no lugar. O histórico de migrations, no schema `goodb`, fica de fora: com outro `--history-schema`, mude o nome ali.

### Os testes

`Databases.cs`, um `TestDatabases` para a execução:

```csharp
using Goodb.Provider.PostgreSql;

namespace MyApp.Tests;

public static class Databases
{
    private static readonly Lazy<Task<TestDatabases>> Run = new(() =>
        TestDatabases.StartAsync(
            Environment.GetEnvironmentVariable("TEST_POSTGRES")
                ?? "Host=127.0.0.1;Port=54329;Username=postgres;Password=postgres",
            connectionString => GoodbPostgres.EnsureCreatedAsync(connectionString).AsTask()
        )
    );

    public static async Task<TestDatabase> CreateAsync() => await (await Run.Value).CreateAsync();

    [After(Assembly)]
    public static async Task StopAsync()
    {
        if (Run.IsValueCreated && Run.Value.IsCompletedSuccessfully)
        {
            await (await Run.Value).DisposeAsync();
        }
    }
}
```

`NoteTests.cs`:

```csharp
using Goodb.Provider.PostgreSql;
using MyApp.Tests.Notebook;

namespace MyApp.Tests;

public class NoteTests
{
    [Test]
    public async Task Each_tenant_sees_its_own_notes()
    {
        await using var database = await Databases.CreateAsync();
        await using var sessions = GoodbPostgres.CreateSessionFactory(database.ConnectionString);
        var school = new NotebookSessionValues { TenantId = Guid.NewGuid() };
        var other = new NotebookSessionValues { TenantId = Guid.NewGuid() };

        await using (var session = await sessions.OpenSessionAsync(school))
        {
            await session.AddNote(Guid.NewGuid(), "ours");
        }

        await using (var session = await sessions.OpenSessionAsync(other))
        {
            await session.AddNote(Guid.NewGuid(), "theirs");
        }

        await using (var session = await sessions.OpenSessionAsync(school))
        {
            var bodies = (await session.Notes()).Select(x => x.Body);

            await Assert.That(string.Join(",", bodies)).IsEqualTo("ours");
        }

        await using (var session = await sessions.OpenSessionAsync(other))
        {
            var bodies = (await session.Notes()).Select(x => x.Body);

            await Assert.That(string.Join(",", bodies)).IsEqualTo("theirs");
        }
    }
}
```

```sh
docker compose up --wait     # in the folder of compose.yaml
dotnet run
```

Cada `[Test]` pega um banco próprio, então os testes podem rodar ao mesmo tempo, e cada banco some quando o teste dele termina. `database.OwnerConnectionString` é o superusuário, para preparar o que a aplicação não pode e olhar o que as policies escondem.

### Com migrations

`EnsureCreatedAsync` cria as tabelas a partir do schema. Um projeto que tem [migrations](../../guides/migrations.md) (em inglês) deveria testá-las no lugar: são elas que a produção executa, com os blocos `sql` delas. O motor não tem API pública, então execute a ferramenta, que precisa da pasta `migrations` e de nenhum build. Instale-a a partir do nuget.org (`dotnet tool install --global Goodb.Tool --prerelease`), escreva a primeira migration (`goodb migration create --name init`) e passe ao `StartAsync` isto no lugar do `EnsureCreatedAsync`:

```csharp
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MyApp.Tests;

public static class Migrations
{
    public static async Task ApplyAsync(string connectionString)
    {
        var start = new ProcessStartInfo(
            "goodb",
            ["migration", "apply", "--migrations-dir", Folder()]
        )
        {
            // Not an argument: the connection string has a password.
            Environment = { ["GOODB_DB"] = connectionString },
        };

        using var apply = Process.Start(start)!;
        await apply.WaitForExitAsync();

        if (apply.ExitCode != 0)
        {
            throw new InvalidOperationException($"'goodb migration apply' ended with {apply.ExitCode}.");
        }
    }

    // Beside this file.
    private static string Folder([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "migrations");
}
```

```csharp
connectionString => Migrations.ApplyAsync(connectionString)
```

Um build com `ContinuousIntegrationBuild` e Source Link não mantém o caminho do arquivo que `[CallerFilePath]` pede. Nesse caso, copie a pasta para a saída (`<None Include="migrations/**" CopyToOutputDirectory="PreserveNewest" />`) e referencie-a a partir de `AppContext.BaseDirectory`.

## O caminho mais leve: uma transação para cada teste

Onde um banco para cada teste é mais do que você precisa, os testes podem compartilhar um banco e cada um desfazer o que fez. Dê à [sessão sobre a sua conexão](sessions-and-transactions.md#em-uma-transação-que-já-está-aberta) uma transação e não faça o commit dela:

```csharp
await using var connection = new NpgsqlConnection(database.ConnectionString); // the role of the application
await connection.OpenAsync();
await using var transaction = await connection.BeginTransactionAsync();

// A session over a connection writes no session values: the test sets each, and Goodb compares them.
await using var setting = new NpgsqlCommand(
    "SELECT set_config('notebook.tenant_id', $1, true)",
    connection,
    transaction
);
setting.Parameters.Add(new NpgsqlParameter<string> { TypedValue = tenant.ToString() });
await setting.ExecuteNonQueryAsync();

await using var session = GoodbPostgres.CreateSession(
    connection,
    transaction,
    new NotebookSessionValues { TenantId = tenant }
);

await session.AddNote(Guid.NewGuid(), "not kept");
// Disposing the transaction without a commit rolls it back.
```

Um schema sem policies nem `session::` não precisa do `set_config` nem dos valores. Não serve quando:

- **o código sob teste faz commit** de uma transação própria, ou chama `BeginTransactionAsync`, que uma sessão dessas recusa (`JoinOrBeginTransactionAsync`, e uma mutation com `with`, definem um savepoint e funcionam);
- **ele usa mais de uma conexão**, como sessões que abre a partir de uma factory, um worker em segundo plano ou duas transações que se encontram em um lock: outra conexão não vê as linhas da sua transação;
- **o tempo importa**: `std::now()` é o instante em que a transação começou, o mesmo durante o teste inteiro;
- **as chaves importam**: uma chave `@generated` que sofreu rollback não é entregue de novo.

Com valores de sessão, cada instrução que depende deles também custa uma ida ao banco a mais ([por quê](multi-tenancy.md#sobre-uma-conexão-que-define-os-valores-por-conta-própria)).

## CI

O mesmo `compose.yaml`, para que o servidor do CI seja o da sua máquina. No GitHub Actions:

```yaml
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 10.0.x
      - run: docker compose up --wait
        working-directory: MyApp.Tests
      - run: dotnet run
        working-directory: MyApp.Tests
```

Um container em `services:` não é usado aqui. Ele só recebe os argumentos do servidor por `command:`, que o GitHub documenta para o GitHub.com e não para o Enterprise Server, e seria uma segunda descrição do mesmo servidor.

## Testcontainers

[Testcontainers](https://dotnet.testcontainers.org/modules/postgres/) é a outra forma de obter o servidor: os testes o iniciam, e nada precisa estar rodando antes. `TestDatabases` recebe a connection string dele.

```sh
dotnet add package Testcontainers.PostgreSql --version 4.14.0
```

```csharp
// Once for the run, and disposed after the TestDatabases.
var server = new PostgreSqlBuilder("postgres:17-alpine")
    .WithCommand("-c", "max_connections=200")
    .WithTmpfsMount("/var/lib/postgresql/data")
    .Build();
await server.StartAsync();

var connectionString = server.GetConnectionString();
```

O builder dele para PostgreSQL desliga `fsync`, `synchronous_commit` e `full_page_writes` por conta própria: apenas para testes, como acima.

## SQLite

Um banco em memória não custa nada para criar e não precisa de Docker, e é um bom teste de uma aplicação **que roda em SQLite**. Não é teste de uma que roda em PostgreSQL:

- **Ele não tem policies.** `@postgres::policy` roda no SQLite **sem o isolamento**: toda sessão lê e grava as linhas de todos os tenants, e um teste de isolamento não prova nada.
- **Ele tem outros tipos.** Um `Uuid`, um `Decimal` e um `DateTime` são guardados como texto, e o que os dois bancos fazem com eles difere ([queries](../../guides/queries.md) (em inglês), [bancos existentes](../../guides/existing-databases.md) (em inglês)).
- **Ele tem outro comportamento**: um escritor por vez, sem row locks (`for update`), sem extensões.
