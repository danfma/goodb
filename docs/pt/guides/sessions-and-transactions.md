# Sessões e transações

Uma sessão é uma conexão que executa as suas queries e mutations. Ela não tem estado: não faz cache de entidades nem rastreia mudanças, então toda leitura, `GetAsync` incluído, vai ao banco de dados. Duas leituras da mesma chave são duas instruções e duas instâncias; guarde a primeira se precisar dela de novo. Abrir uma sessão não inicia uma transação.

## Conectando ao PostgreSQL

`GoodbPostgres.CreateSessionFactory` recebe uma connection string, ou um data source do Npgsql que você configurou, para o que uma string não diz, como um certificado, uma senha que muda ou conexões compartilhadas com outro código:

```csharp
await using var dataSource = new NpgsqlDataSourceBuilder(connectionString).Build();
await using var factory = GoodbPostgres.CreateSessionFactory(dataSource);
```

- O data source continua sendo seu: o dispose da factory não faz o dispose dele.
- `GoodbPostgres.EnsureCreatedAsync` recebe o resultado de `GoodbPostgres.CreateDataSource(dataSource)`.
- `NpgsqlSlimDataSourceBuilder` deixa recursos de fora. Chame `EnableArrays()` nele, que as coleções precisam, e `EnableTransportSecurity()` para criptografar. Sem arrays, abrir uma sessão lança `InvalidOperationException` com a linha a adicionar. A primeira sessão do data source pergunta ao driver, o que não envia nada ao servidor.
- Com uma connection string, `SSL Mode` significa o que significa para o Npgsql: sem ele, a conexão é criptografada quando o servidor oferece, e não é quando não oferece. Use `SSL Mode=VerifyFull` onde ela precisa ser.

### A versão do Npgsql

O provider é compilado contra o Npgsql 9.0.3, a versão mais baixa que o pacote dele aceita, e uma aplicação pode executá-lo em uma posterior, como faz um projeto em EF Core 10. Toda mudança é testada no **11.0.0**. O que depende do driver também é testado no **9.0.3** e no **10.0.4** todas as noites e antes de cada release; nenhuma outra versão é testada.

- O que o Npgsql 10 muda nas suas próprias queries sobre a sua própria conexão está nas release notes dele: `date` e `time` lidos sem um tipo dão `DateOnly` e `TimeOnly`, e `PostgresException.BatchCommand` é `null`, a menos que a connection string diga `Include Failed Batched Command=true`. Nenhum dos dois precisa de configuração para o Goodb.
- O Npgsql 11 dá o erro de um valor que não consegue gravar, como um texto com metade de um surrogate pair, como `InnerException` de uma `InvalidCastException`. Versões anteriores o lançam diretamente.
- Para rodar os testes do repositório em outra versão: `-p:TestNpgsqlVersion=10.0.4`, com `-p:TestFramework=net10.0` para o .NET 10. O provider continua compilado contra a mais baixa, como no pacote.

### Prepared statements

Uma `SqlStatement` é um texto e os seus parâmetros. Ela não prepara nada, e nenhum código do Goodb chama `Prepare`. Se o PostgreSQL prepara um statement é decisão do Npgsql, na connection string:

```text
Host=db;Database=shop;Username=app;Max Auto Prepare=50;Auto Prepare Min Usages=5
```

- `Max Auto Prepare` é quantos statements uma conexão mantém preparados. É `0`, ou seja, desligado, a menos que você diga.
- `Auto Prepare Min Usages` é quantas vezes um texto é enviado em uma conexão antes de ser preparado (5, a menos que você diga).
- Quem decide é o texto. Uma unit tem um texto, exceto uma com cláusulas sob `when`: ela tem um para cada combinação dos valores informados, e cada um conta.
- Atrás de um pooler em modo de transação, como o PgBouncer, uma conexão do Npgsql encontra várias conexões do servidor, e um prepared statement pertence a uma delas. O PgBouncer os acompanha a partir da versão 1.21, onde o `max_prepared_statements` dele não é `0`. Com uma versão anterior, ou com `0`, deixe o `Max Auto Prepare` desligado.

## Registrando o SQL em log

Dê à factory um `ILoggerFactory`, e toda instrução que o Goodb envia é registrada, da mesma forma no PostgreSQL e no SQLite:

```csharp
await using var factory = GoodbPostgres.CreateSessionFactory(
    connectionString,
    new PostgreSqlOptions { LoggerFactory = loggerFactory, LogParameterValues = false }
);
```

O SQLite recebe `SqliteOptions`, com os mesmos dois e o que só o SQLite tem. Todo `CreateSessionFactory` e `CreateDataSource` recebe as opções do seu provider. Sem um `LoggerFactory`, nada é acrescentado às sessões.

Com um logger, uma leitura por chave no SQLite alocou cerca de 0,35 KB a mais do que sem ele, com `Debug` desligado (13 KB sem), e 0,03 KB a mais com a categoria desligada; a diferença de tempo ficou dentro do ruído do benchmark (`LoggedReadByKeyBenchmarks`).

### ASP.NET Core

```csharp
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<ISessionFactory>(services =>
    GoodbPostgres.CreateSessionFactory(
        builder.Configuration.GetConnectionString("App")!,
        new PostgreSqlOptions { LoggerFactory = services.GetRequiredService<ILoggerFactory>() }
    )
);
```

A categoria é `Goodb.Sql`, filtrada no `appsettings.json` como qualquer outra:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Goodb.Sql": "Debug"
    }
  }
}
```

`"Debug"` mostra toda instrução, `"Warning"` (ou `"Information"`) só as falhas, `"None"` nada.

### Uma aplicação de console

Com o pacote `Microsoft.Extensions.Logging.Console`:

```csharp
using Goodb.Provider.Sqlite;
using Microsoft.Extensions.Logging;

using var loggerFactory = LoggerFactory.Create(logging =>
    logging.AddSimpleConsole().AddFilter("Goodb.Sql", LogLevel.Debug)
);

await using var factory = GoodbSqlite.CreateSessionFactory(
    "Data Source=app.db",
    new SqliteOptions { LoggerFactory = loggerFactory }
);
```

### O que é registrado

Os números e nomes são constantes de `SqlLogEvents`, em `Goodb.Core.Persistence.Logging`, e não mudam.

| Id | Nome | Nível | Propriedades |
| --- | --- | --- | --- |
| 1001 | `StatementExecuted` | Debug | `Sql`, `ElapsedMilliseconds`, `Rows`, `Parameters` |
| 1002 | `StatementStopped` | Debug | as mesmas |
| 1003 | `StatementFailed` | Error | as mesmas, e a exceção |
| 1004 | `StatementCancelled` | Debug | as mesmas |
| 1011 | `TransactionBegun` | Debug | `ElapsedMilliseconds` |
| 1012 | `TransactionCommitted` | Debug | `ElapsedMilliseconds` |
| 1013 | `TransactionRolledBack` | Debug | `ElapsedMilliseconds` |
| 1014 | `SchemaLocked` | Debug | `ElapsedMilliseconds` |
| 1015 | `TransactionFailed` | Error | `Operation`, `ElapsedMilliseconds` e a exceção |
| 1016 | `TransactionCancelled` | Debug | `Operation`, `ElapsedMilliseconds` |
| 1017 | `SavepointSet` | Debug | `ElapsedMilliseconds` |
| 1018 | `SavepointReleased` | Debug | `ElapsedMilliseconds` |
| 1019 | `SavepointRolledBack` | Debug | `ElapsedMilliseconds` |
| 1021 | `ConnectionFailed` | Error | `ElapsedMilliseconds` e a exceção |
| 1022 | `ConnectionCancelled` | Debug | `ElapsedMilliseconds` |

- Cada instrução tem uma entrada. `Rows` são as linhas afetadas por uma escrita, ou as linhas lidas; em uma falha ou um cancelamento, as linhas lidas até ali. Uma instrução para a qual o driver não conta linhas, como a criação de uma tabela no PostgreSQL, informa `-1`.
- Uma leitura é um stream: o tempo dela vai da chamada até o fim da enumeração ou o seu dispose, incluindo o tempo que o seu código gasta em cada linha. Uma query que nunca é enumerada não envia nada nem registra nada; um enumerator que nunca passa por dispose também não registra nada.
- As instruções de uma mutation que viajam juntas têm uma entrada cada, com o tempo do lote inteiro. Fora de uma transação e de um bloco [`atomic`](#tudo-ou-nada-atomic), não há `TransactionBegun` nem `TransactionCommitted` para elas. Um bloco registra o que envia: os eventos de uma transação, ou de um savepoint.
- `StatementStopped` diz que o dispose da enumeração foi feito antes do fim. `GetAsync`, `QuerySingleOrDefault`, um `select one` e uma mutation que retorna uma linha só pegam essa linha e param, então essa é a entrada habitual deles.
- Uma instrução que o chamador cancelou com o token dele não é um erro. Um `TransactionCancelled` de um rollback no SQLite vem depois que a transação já sofreu rollback: só a chamada foi cancelada.
- Uma conexão que abre não gera entrada; uma que não abre, como com uma senha errada, é `ConnectionFailed`, assim como uma cujo `ConfigureConnection` lança.
- Uma exceção lançada pelo seu logger não é capturada, como é usual com `ILogger`: ela chega ao chamador, também depois de um commit que de fato manteve o trabalho.
- No PostgreSQL, o `BEGIN` viaja com a próxima instrução, então `TransactionBegun` não leva tempo próprio.
- Com `Debug` desligado, os parâmetros de uma instrução que falha são lidos de novo para a entrada dela, depois da falha: um converter seu roda mais uma vez, e uma coleção alterada nesse meio tempo é escrita como está então.
- O que um provider envia abaixo do port do Goodb não é registrado: os `PRAGMA`s do SQLite, o `BEGIN` e o `COMMIT` que ele faz em volta de uma escrita fora de uma transação, o rollback de uma sessão que passa por dispose com a transação aberta, ou as queries do Npgsql sobre tipos. Os [valores de uma sessão](multi-tenancy.md) e a verificação da role dela também não são. O Npgsql tem um log próprio para o que chega ao driver.
- Os comandos `goodb migration` não são registrados.

`EnsureCreatedAsync` é registrado quando recebe um data source criado com as opções; com uma connection string não é:

```csharp
await using var dataSource = GoodbPostgres.CreateDataSource(connectionString, options);
await GoodbPostgres.EnsureCreatedAsync(dataSource);
```

### Valores de parâmetros

São dados dos seus usuários, então por padrão uma entrada cita apenas as posições: `$1=?, $2=?` no PostgreSQL, `@p1=?, @p2=?` no SQLite. `LogParameterValues = true` escreve os valores:

| Valor | Escrito como |
| --- | --- |
| null | `null` |
| texto, e `Json` ou `JsonText`, que são texto | `'…'`, com quebras de linha como escapes, como `\r` e `\n` |
| `byte[]` | hexadecimal, `0x0A1B` |
| números, `bool`, `Guid` | na cultura invariante |
| datas e horas | ISO 8601 |
| listas e arrays, como os de `in` ou de uma coleção de valores | `[1, 2, 3]` |
| maps | `{'key': 1}` |

O texto para em 200 caracteres e informa o tamanho (`'aaa…' (5000 characters)`), o binário em 100 bytes (`0x…… (300 bytes)`), e uma lista ou um map para de listar itens depois de passar de 200 caracteres (`… (1000 items)`).

**A exceção do driver é registrada como ela é, e pode conter valores, não importa o que `LogParameterValues` diga.**

- O Npgsql omite o detalhe de um erro (`Key (email)=(…) already exists` aparece como `Detail redacted…`), a menos que a connection string tenha `Include Error Detail=true`. Não o ligue onde o log não pode conter dados.
- A mensagem do próprio PostgreSQL não é ocultada. Algumas citam o valor que não conseguiram aceitar, como `invalid input syntax for type integer: "…"`, e uma função sua que gera um erro diz o que você escreveu nela.
- Uma exceção lançada enquanto uma linha é lida para os seus tipos pode citar o valor armazenado.

Filtre as entradas `Error`, ou o que o seu logger escreve de exceções, se isso importa.

## Uma unit, um commit

Fora de uma transação, cada unit faz o próprio commit assim que termina:

```csharp
await using var session = await factory.OpenSessionAsync();
await session.CreateUser(id, "ada@example.com", DateTime.UtcNow); // already durable
```

O Goodb não abre nenhuma transação que ninguém pediu. Uma mutation de [vários comandos](mutations.md#vários-comandos-e-atomic) não envia `BEGIN` nem define savepoint fora de um bloco `atomic`, em nenhum dos bancos, também quando um `with` leva mais de uma ida ao banco: **o que um comando gravou antes de outro falhar pode permanecer** quando não há transação. Uma transação sua desfaz isso, como faz com quaisquer duas chamadas.

Um comando é sempre tudo ou nada, também quando o Goodb faz dele várias instruções, como de um que altera uma [coleção com tabela própria](references-and-collections.md#coleções-com-tabela-própria): ele entra na sua transação ou no bloco dele, ou envia um `BEGIN` e um `COMMIT` próprios, uma ida ao banco a mais.

Um `StatementBatch` que você mesmo monta e executa com `ExecuteBatchAsync` é enviado uma vez: depois de uma falha, fora de uma transação, as instruções dele podem ter gravado, então monte um novo. Depois que uma chamada o pegou, ele não aceita outra instrução.

As instruções que não precisam de nenhum valor do banco entre si são enviadas juntas, então um pai e os filhos, com chaves que você fornece, levam uma única ida ao banco no PostgreSQL. Você não escreve nada para isso, e nem isso nem o que o PostgreSQL desfaz por conta própria quando um lote desses falha é uma promessa da linguagem.

Quando uma mutation grava em mais de um comando, não todos em um único bloco `atomic`, e esses comandos não conseguem viajar em uma ida ao banco no PostgreSQL (por exemplo, porque um comando posterior precisa de uma chave `@generated` ou `@default(f())` vinculada por `with`), ou em qualquer mutation com vários comandos de um projeto cujo `GoodbDatabases` seja só `Sqlite`, o build e o `goodb-language-server` emitem o warning **`ORM585`**, citando o primeiro comando que permaneceria gravado. Um comando único nunca gera o warning, mesmo quando o Goodb faz dele várias instruções, e tampouco uma mutation com `atomic(mode: "checkpoint")` (que já se recusa a rodar fora de uma transação). O build não consegue ver uma transação aberta pelo chamador, então o warning continua aparecendo se você sempre chama a mutation dentro de uma: envolva os comandos em `atomic { … }` (o que não custa nada dentro de uma transação da sessão), ou silencie o warning de propósito no `.csproj` com `<NoWarn>$(NoWarn);ORM585</NoWarn>`.

## Tudo ou nada: `atomic`

Um bloco nunca fica salvo pela metade: uma falha do banco, uma linha que não vem (um trigger que transforma um `insert` em nada), um [converter](custom-types-and-database-features.md#tipos-próprios-em-c) seu que lança e um cancelamento desfazem tudo.

| Modo | Sem uma transação | Dentro de uma transação da sessão |
| --- | --- | --- |
| `atomic` (`mode: "transaction"`) | **Enviado:** `BEGIN` com as instruções, `COMMIT` depois que as respostas foram lidas. **Uma falha:** nada do bloco é mantido. | **Enviado:** só as instruções, como parte da sua transação. **Uma falha:** o `CommitAsync` da sua transação lança, e nada dela é mantido. |
| `atomic(mode: "checkpoint")` | **Enviado:** nada. **É recusado** com `InvalidOperationException` antes de qualquer instrução da mutation, também das que estão fora do bloco. | **Enviado:** `SAVEPOINT` com as instruções, `RELEASE` depois que as respostas foram lidas. **Uma falha:** só o bloco é desfeito e a chamada lança; a sua transação continua e **ainda pode receber commit**. |

- **Dentro de uma transação, nada fica salvo antes de você fazer o commit.** O retorno da chamada diz apenas que o bloco não falhou.
- `COMMIT` e `RELEASE` são uma ida ao banco depois das respostas. Sem uma transação, um bloco leva uma ida ao banco a mais que as instruções dele; um `"checkpoint"` também leva uma a mais.
- O que está fora do bloco não é desfeito por ele, e segue as regras acima. Dentro da sua transação, uma falha ali proíbe o commit, inclusive de um bloco `"checkpoint"` que já tinha rodado, quer o banco tenha recusado uma instrução, quer o C# a tenha encontrado depois que uma rodou: um `update` ou um `delete` com `returning one` em um `with` que não corresponde a nenhuma linha, um `insert` que um trigger transformou em nada ou uma chave de outro dono em um binding.
- Em uma [transação da sua aplicação](#em-uma-transação-que-já-está-aberta), o Goodb não pode proibir o commit, então os dois modos definem um savepoint: uma falha desfaz o bloco, e a sua transação continua.
- Um savepoint que não consegue sofrer rollback não mantém nada: o commit continua proibido, e uma transação da sua aplicação é encerrada, como [descrito abaixo](#em-uma-transação-que-já-está-aberta).

## Várias units, uma transação

Inicie uma transação para agrupar units. Toda chamada na sessão roda dentro dela, então nada precisa ser passado de um lado para outro:

```csharp
await using var session = await factory.OpenSessionAsync();
await using var transaction = await session.BeginTransactionAsync();

await session.CreateList(listId, "Groceries");
await session.CreateTodo(todoId, "Milk", 0, false, listId);

await transaction.CommitAsync();
```

- Sem `CommitAsync`, o dispose da transação ou da sessão faz rollback de tudo.
- Se uma chamada falha dentro da transação, o `CommitAsync` lança. Faça o dispose da transação e execute a unidade de trabalho inteira de novo. A exceção é uma falha dentro de um bloco [`atomic(mode: "checkpoint")`](#tudo-ou-nada-atomic), que é desfeito sozinho.
- Algumas chamadas lançam antes de enviar qualquer coisa e deixam a transação como estava, apta a receber commit: um `skip` ou `take` negativo, e uma data e hora do tipo errado passada a uma mutation de vários comandos, que é verificada antes da primeira instrução. Uma mutation que lança depois que uma instrução dela rodou proíbe o commit, também quando nenhuma instrução falhou: a um `insert` que um trigger do banco transforma em nada falta a linha que ele deve dar.
- Um `returning` que não encontra nenhuma linha não é uma falha: ele dá uma lista vazia, ou `null` com `one` ([Returning](mutations.md#returning)).
- Depois que a transação termina, a sessão volta a um commit por unit e pode iniciar outra transação.
- As units de um [grupo](advanced-units.md#grupos) participam como qualquer outra: `session.Todos.Create(…)` e `transaction.Session.Todos.Create(…)` rodam dentro da transação.
- Uma query que [bloqueia linhas](shapes-joins-and-subqueries.md#locks-de-linha) só roda dentro de uma transação, e as mantém até ela terminar.

### Várias leituras de um mesmo momento, e só leitura

Passe ao `BeginTransactionAsync` as opções da transação. `IsolationLevel` é o de `System.Data`:

```csharp
await using var transaction = await session.BeginTransactionAsync(
    new SessionTransactionOptions { Isolation = IsolationLevel.RepeatableRead, IsReadOnly = true },
    cancellationToken);

var orders = await session.OrdersOf(customerId);
var payments = await session.PaymentsOf(customerId); // of the same moment as the orders

await transaction.CommitAsync(cancellationToken);
```

- `Isolation` é `ReadCommitted`, `RepeatableRead` ou `Serializable`; qualquer outro é uma `ArgumentException`. Sem ele, a transação tem o nível de uma sem opções.
- **PostgreSQL**: com `ReadCommitted`, o padrão dele, cada query vê o que foi salvo antes de ela começar. A partir de `RepeatableRead`, todas veem o momento da primeira query. O nível viaja com a primeira instrução e não acrescenta nenhum round trip.
- **SQLite**: uma transação é serializable, o que atende a cada um dos três.
- `IsReadOnly = true` faz o banco recusar toda escrita com a exceção do driver: `PostgresException` com `SqlState` `25006`, `SqliteException` com código de erro 8. Como depois de qualquer chamada que falha, a transação não pode mais receber commit. No PostgreSQL, isso custa um round trip quando a transação começa, e recusa também uma query que [bloqueia linhas](shapes-joins-and-subqueries.md#locks-de-linha-em-uma-query-for-update); um SQL seu ainda consegue gravar em uma tabela temporária. No SQLite, uma transação dessas [não obtém o lock de escrita](#locks-e-esperas-no-sqlite).
- Em `RepeatableRead` e `Serializable`, o PostgreSQL pode recusar uma instrução ou o commit por causa do que outra transação fez: `PostgresException` com `SqlState` `40001`. O Goodb não tenta nada de novo. Faça rollback e execute a unidade de trabalho inteira de novo.
- Os valores da sessão, as policies, os blocos `atomic` e os savepoints funcionam como em qualquer outra transação. `JoinOrBeginTransactionAsync` não aceita opções, e uma sessão sobre [uma transação sua](#em-uma-transação-que-já-está-aberta) também não: quem a iniciou escolheu.

### Um commit que o banco recusa

Uma chave estrangeira com [`@checked_at(commit)`](references-and-collections.md#chaves-estrangeiras) é verificada no commit, então um commit pode falhar depois que todas as chamadas correram bem. É igual nos dois bancos:

- O `CommitAsync` lança a exceção do driver, uma `DbException`: `PostgresException` com `SqlState` `23503`, ou `SqliteException` com `SqliteExtendedErrorCode` 787 (`FOREIGN KEY constraint failed`, que não diz qual chave).
- **A transação terminou, e nada dela é mantido.** O próprio SQLite a deixa aberta depois de um commit desses; o Goodb faz o rollback, para que nenhum lock fique. Não dá para corrigi-la e fazer o commit de novo: um segundo `CommitAsync` lança `InvalidOperationException`. A sessão continua utilizável. Inicie outra transação e execute a unidade de trabalho inteira de novo.
- Um bloco `atomic` sem transação falha da mesma forma, a partir da chamada da mutation. Dentro de uma transação da sessão, o que o bloco deixou é verificado pelo commit da transação.
- Sem uma transação, a chamada que gravou a linha lança, e nada da instrução dela é mantido. Uma chamada que retorna linhas também lança, depois da última.
- **Uma transação da sua aplicação** recebe commit de você. No SQLite, ela continua aberta depois de um commit que falha: faça rollback, ou grave a linha que falta e faça o commit de novo. O PostgreSQL já fez o rollback dela.

## Duas transações ao mesmo tempo

Uma sessão tem uma conexão e, portanto, no máximo uma transação ativa. Abra uma sessão por transação. Cada transação carrega a própria sessão, então o código mostra onde cada chamada roda:

```csharp
await using var orders = await ordersSession.BeginTransactionAsync();
await using var audit = await auditSession.BeginTransactionAsync();

await audit.Session.RecordAttempt(attemptId);
await audit.CommitAsync(); // kept even if the order fails

await orders.Session.CreateOrder(orderId);
await orders.CommitAsync();
```

## Código que precisa ser atômico onde quer que rode

`JoinOrBeginTransactionAsync` entra na transação do chamador, ou inicia uma quando não há nenhuma:

```csharp
static async Task Transfer(ISession session, Guid from, Guid to, int amount)
{
    await using var transaction = await session.JoinOrBeginTransactionAsync();

    await session.Withdraw(from, amount);
    await session.Deposit(to, amount);

    await transaction.CommitAsync();
}
```

Quando ela entrou em uma transação existente, o commit só informa que esta parte terminou, e quem decide é a transação externa. Sair sem o commit torna impossível fazer o commit da transação externa.

## Em uma transação que já está aberta

Uma aplicação que adota o Goodb aos poucos tem unidades de trabalho que outro código abre. Dê à sessão a conexão e a transação, e o Goodb grava nelas:

```csharp
await using var connection = await dataSource.OpenConnectionAsync();
await using var transaction = await connection.BeginTransactionAsync();

await using (var session = GoodbPostgres.CreateSession(connection, transaction))
{
    await session.CreateOrder(orderId);
}

await using var audit = new NpgsqlCommand("INSERT INTO audit (order_id) VALUES ($1)", connection, transaction);
audit.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = orderId });
await audit.ExecuteNonQueryAsync();

await transaction.CommitAsync(); // both, or neither
```

`GoodbSqlite.CreateSession` recebe um `SqliteConnection` e um `SqliteTransaction`. Os dois aceitam as opções do seu provider (`PostgreSqlOptions`, `SqliteOptions`), como para [registrar o SQL em log](#registrando-o-sql-em-log).

- **A conexão e a transação continuam suas.** O dispose da sessão não fecha nem faz dispose de nada que ela não tenha iniciado, e o Goodb nunca faz commit nem rollback da sua transação. O que a sessão gravou é mantido ou descartado quando você a encerra. A única exceção é uma unit que não pode sofrer rollback sozinha, descrita abaixo: o Goodb então encerra a transação, sem salvar nada.
- `BeginTransactionAsync` lança `InvalidOperationException` em uma sessão dessas. Ela não conseguiria cumprir a promessa: nada impede você de fazer commit de uma parte que ficou sem commit.
- Uma query que [bloqueia linhas](shapes-joins-and-subqueries.md#locks-de-linha) as bloqueia na sua transação, até você encerrá-la.
- `JoinOrBeginTransactionAsync`, e portanto todo bloco [`atomic`](#tudo-ou-nada-atomic), define um **savepoint**. Um bloco que falha não deixa nada, e a sua transação continua, também no PostgreSQL. Um comando fora de um bloco não define nenhum, a menos que o Goodb faça dele várias instruções. Quando é você quem o usa, tudo o que roda na conexão até o commit dele, incluindo as suas próprias instruções, é desfeito se você sair sem um.
- **Encerre uma unit depois dos seus readers.** O PostgreSQL não aceita rollback enquanto um reader roda, e um commit seu então manteria o trabalho da unit. Por isso o Goodb **fecha a sua conexão** quando uma unit é abandonada, ou recebe commit, enquanto um reader seu roda: nada da transação é salvo, e a sua próxima instrução ou commit lança. O mesmo acontece quando um savepoint seu levou junto o da unit (no SQLite, a transação inteira sofre rollback). `CommitAsync`, `RollbackAsync` e o dispose da sessão dizem isso com `InvalidOperationException`; sair de uma unit com `await using` é silencioso, e o que falha é o seu commit. Execute a unidade de trabalho inteira de novo.
- Qualquer outra instrução que falha faz o que faz no driver: o PostgreSQL recusa todas as instruções seguintes até você fazer rollback (erro `25P02`), o SQLite desfaz só aquela instrução, a menos que uma cláusula de conflito encerre a transação.
- Configurações da transação, como `set_config('app.tenant', 'acme', true)`, valem para as queries do Goodb, inclusive row level security.
- Uma sessão sobre uma conexão não envia **valores de sessão**. Sem eles, tabelas com uma [policy](multi-tenancy.md) e units que leem `session.x` são recusadas antes de qualquer envio. Se você mesmo define os valores na sua transação, entregue-os à sessão, `CreateSession(connection, transaction, new SchoolSessionValues { … })`: o Goodb compara as configurações antes de cada instrução que depende delas, ao custo de uma ida ao banco cada, e não grava nenhuma. Veja [as formas e as regras](multi-tenancy.md#sobre-uma-conexão-que-define-os-valores-por-conta-própria).
- Use uma sessão depois da outra, não duas ao mesmo tempo, e faça o dispose de uma sessão antes que a transação dela termine. O Npgsql reutiliza o objeto de transação, então uma sessão mantida por mais tempo só é recusada até a conexão iniciar a próxima. Pelo mesmo motivo, não faça commit da sua transação com uma unit ainda aberta: se você iniciar outra antes de sair da unit, o PostgreSQL a toma por aquela, não encontra savepoint, e o Goodb fecha a conexão, descartando a nova transação.

Sem uma transação, `CreateSession(connection)` se comporta como uma sessão de uma factory sobre a sua conexão: cada unit faz o próprio commit, e `BeginTransactionAsync` inicia uma transação que pertence à sessão. No PostgreSQL, informe a transação sempre que a conexão estiver em uma: o Npgsql executa todo comando nela, e o Goodb não tem como perguntar. O SQLite é consultado, e recusa.

Antes de qualquer envio, a sessão lança `InvalidOperationException` para uma conexão que não está aberta ou ainda executa um reader, e para uma transação que terminou (ou que o próprio SQLite desfez). Uma transação de outra conexão é uma `ArgumentException`.

### O que a sessão coloca em uma conexão SQLite

Uma conexão que o Goodb não abriu recebe, uma única vez, o que as conexões dele recebem:

- a collation `goodb_decimal` e as funções `goodb_*` que o SQL gerado chama, e `goodb_reader_probe`, pela qual um reader em execução é encontrado;
- `PRAGMA foreign_keys = ON`, se estiver desligado; fica ligado. O SQLite ignora o pragma dentro de uma transação, então uma sessão sobre uma transação de uma conexão dessas lança. Uma connection string com `Foreign Keys=False` é recusada.

As funções que o seu schema declara são suas para registrar na conexão, como `SqliteOptions.ConfigureConnection` faz para uma factory, que uma sessão sobre a sua conexão não executa.

## Uma chamada por vez

Uma sessão tem uma conexão e executa uma chamada por vez. Termine uma chamada, incluindo um `await foreach`, antes da próxima; abra outra sessão para trabalho que roda ao mesmo tempo.

- O **PostgreSQL** recusa uma segunda chamada com `NpgsqlOperationInProgressException`: duas chamadas de uma vez, e também uma chamada, um `CommitAsync` ou um `BeginTransactionAsync` enquanto uma query ainda está sendo enumerada (o último lança `InvalidOperationException`). Um rollback chamado enquanto um `CommitAsync` espera também é recusado, assim como um segundo `CommitAsync` (com `InvalidOperationException`): o primeiro commit segue, e a transação continua ativa até ele terminar. Um commit ou um rollback recusado porque uma query ou outra instrução está rodando ou sendo enumerada é outra história: ele descarta a transação, que sofre rollback (pela chamada em execução, quando ela termina, se houver uma), e não dá para continuar lendo uma query.
- O **SQLite** permite que uma sessão grave, e faça commit, enquanto enumera a própria query, mas não que faça commit enquanto as linhas de uma escrita com `returning` ainda precisam ser lidas. Código que depende disso falha no PostgreSQL. Enquanto uma chamada que grava fora de uma transação, um `BeginTransactionAsync` ou um `CommitAsync` não terminou, outra chamada na mesma sessão lança `InvalidOperationException`; só um rollback ou o dispose da sessão são aceitos. Os dois desistem de um `CommitAsync` que está esperando; um begin ou uma escrita fora de transação que está esperando só é abandonado pelo token ou pelo dispose da sessão. Aguarde a chamada abandonada antes de usar a sessão de novo. Quando um rollback e um commit em espera se encontram, o commit pode já ter vencido, e então o rollback não tem nada a desfazer e termina sem erro: o resultado do `CommitAsync` diz qual dos dois aconteceu.
- O dispose de uma sessão SQLite espera pelo que está usando a conexão: uma tentativa de uma espera, o primeiro passo de uma instrução (todas as linhas, em uma escrita fora de transação), então a thread que faz o dispose pode ficar bloqueada por esse tempo. Ele não espera pelas demais linhas de uma query que ainda está sendo enumerada: encerre a enumeração primeiro. Binders de parâmetros e materializadores de linhas podem rodar enquanto a sessão segura a conexão: eles não podem esperar por outra thread que faça dispose, commit ou rollback dessa mesma sessão.

## Dispose enquanto uma chamada roda

Um chamador que para de esperar por uma chamada (`Task.WaitAsync` com limite de tempo, `Task.WhenAny`) e sai do seu `await using` faz o dispose de uma sessão que ainda está ocupada. O dispose da sessão é feito na hora, e ela não aceita mais nenhuma instrução, mas a chamada em si pode continuar. Depois disso, um `CommitAsync` do provider da sessão (`IDbSession`) lança `ObjectDisposedException`: essa chamada não fez commit de nada. A transação sofreu rollback, a menos que um `CommitAsync` anterior tivesse terminado ou ainda esteja rodando, caso em que o resultado dele diz o que foi mantido. Um `RollbackAsync` não tem nada a fazer; o PostgreSQL o recusa, com a mesma exceção, enquanto a chamada abandonada ainda roda. A transação de um `ISession` recusa os dois como já concluída.

- **PostgreSQL**: o dispose não lança nem espera, e não cancela nada. A chamada em execução mantém a conexão e a devolve ao pool quando termina. Assim, um pool pode ficar com uma conexão a menos pelo tempo que essa chamada levar: até o command timeout para uma instrução, e até o lock ser liberado para um commit ou para o lock de schema que uma migration espera. Para encerrar uma chamada antes, passe a ela um cancellation token e cancele-o.
  - O que a chamada faz é mantido ou não como se a sessão ainda estivesse lá. Um commit segue, e o resultado dele é a resposta do banco, também quando fechar a conexão falha depois. Uma escrita fora de transação faz o próprio commit. O trabalho dentro de uma transação que não estava em commit sofre rollback quando a chamada termina.
  - A chamada abandonada ainda retorna ou lança para quem a aguarda. Uma query dá a linha pela qual estava esperando e lança `ObjectDisposedException` quando lhe pedem a próxima.
  - Com o dispose feito entre duas linhas de uma query, quando nenhuma chamada está rodando, a sessão fecha ali mesmo. O driver primeiro lê o resto da resposta, então esse dispose pode esperar pelo servidor.
- **SQLite**: o dispose desiste de uma escrita ou de um `BeginTransactionAsync` que espera por um lock, que então lança `ObjectDisposedException`, e de um commit que espera, que falha. Ele espera por uma instrução em execução, como descrito acima. Nenhum lock é deixado para trás.

## Depois de um erro

- Dentro de uma transação, depois que uma chamada falhou ou foi cancelada, faça rollback: o commit é recusado. Depois que uma instrução falhou, o PostgreSQL também recusa todas as chamadas seguintes daquela transação, inclusive leituras (erro `25P02`); o SQLite as executa, e o que elas gravaram some com o rollback. Quando o erro é um que faz o SQLite desfazer a transação inteira, a próxima chamada lança `InvalidOperationException`.
- Fora de uma transação, a sessão continua utilizável.
- Uma sessão PostgreSQL cuja conexão quebrou continua quebrada: faça o dispose e abra outra. Um commit que foi enviado e falhou porque a conexão quebrou não diz se aconteceu.
- Quando o driver já sabe que a conexão quebrou, o commit não é enviado, e nada foi salvo. O `CommitAsync` lança `LostTransactionException`, uma `DbException` com `IsTransient`. Na transação de um `ISession`, ele lança `InvalidOperationException` quando uma chamada tinha falhado antes, como depois de qualquer chamada que falha. Quando o commit é o primeiro a encontrar a quebra, ele é enviado, e não se sabe o que foi feito dele: qualquer outra `DbException`.

## Locks e esperas no SQLite

Um banco SQLite tem um escritor por vez, e no journal mode padrão um escritor só consegue fazer commit quando ninguém está lendo. O Goodb espera pelos dois pelo tempo que `Default Timeout` na connection string disser (30 segundos se não informado; `0` é sem limite), e então lança `SqliteException` com código de erro 5. O que segue é sobre um banco em um arquivo. Um banco compartilhado em memória bloqueia tabela por tabela, e uma escrita que encontra a tabela sendo lida fica por conta do driver, que não olha o token.

- Uma escrita fora de transação roda entre um `BEGIN IMMEDIATE` e um `COMMIT` próprios. Uma mutation que retorna uma linha, incluindo um `insert`, só a entrega depois do commit, então uma linha que você recebeu está armazenada. Quando a chamada lança, nada foi gravado. O Goodb reconhece uma escrita pela primeira palavra (`INSERT`, `UPDATE`, `DELETE`, `REPLACE`), como em toda instrução que ele gera; um SQL seu que começa com `WITH` ou um comentário fica por conta do driver.
- `BeginTransactionAsync` emite `BEGIN IMMEDIATE`, então obtém o lock de escrita de imediato. Uma segunda transação espera ali, mesmo que só pretenda ler, e então lê o que a primeira salvou. No PostgreSQL, as duas começam sem esperar.
- Com `IsReadOnly = true`, ele emite um `BEGIN` simples e não obtém o lock de escrita: a transação começa enquanto outra sessão grava, e várias leem ao mesmo tempo. O momento dela é o da sua primeira leitura. No journal mode padrão, um escritor não consegue fazer commit a partir dessa leitura até a transação terminar, então mantenha-a curta; com `PRAGMA journal_mode = WAL`, o escritor faz commit, e a transação continua vendo o que havia antes.
- Um token cancelado encerra a espera de uma escrita, de `BeginTransactionAsync` e de `CommitAsync`. Um commit cancelado ou que estoura o tempo faz rollback da transação.
- Uma leitura que precisa esperar, porque um escritor está fazendo commit, não olha o token até o lock ser liberado ou o tempo limite acabar.

Algumas esperas não têm como terminar, porque quem segura o lock está esperando por você. Cada uma destas lança depois do tempo limite:

- Gravar por uma sessão, ou fazer commit de uma transação dela, enquanto o `await foreach` de outra sessão no mesmo código ainda está aberto. Leia as linhas primeiro (junte-as em uma lista) e depois grave.
- Iniciar uma segunda transação antes que a primeira, no mesmo código, tenha terminado.

Uma transação que outra ferramenta inicia no mesmo arquivo costuma ser **deferred**: ela obtém o lock na primeira instrução, não no começo. Duas transações dessas que leem e depois gravam bloqueiam uma à outra, e uma delas recebe o erro 5, não importa quanto tempo esteja disposta a esperar. Ela precisa fazer rollback e rodar de novo. As transações do Goodb são immediate e não fazem isso umas com as outras.

## Migrando de `session.CommitAsync()`

As sessões costumavam iniciar uma transação ao abrir, e `ISession` tinha `CommitAsync` e `RollbackAsync`. Os dois foram removidos, então todo ponto de chamada antigo deixa de compilar. Escolha para cada um:

| Antes | Depois |
| --- | --- |
| Uma unit e depois `session.CommitAsync()` | Apague o commit. |
| Várias units e depois `session.CommitAsync()` | `await using var transaction = await session.BeginTransactionAsync();` antes delas e `transaction.CommitAsync()` depois. |
| `session.RollbackAsync()` | Inicie uma transação e faça o dispose sem commit, ou chame `transaction.RollbackAsync()`. |
| Escritas sem commit, para descartá-las | **Nenhum erro de compilação, e agora elas são mantidas.** Inicie uma transação e não faça o commit. |
| `GetAsync` repetido para a mesma chave, contando com a instância em cache | **Nenhum erro de compilação, e agora cada chamada lê o banco.** Guarde a primeira instância. |
| Várias leituras que precisam de um mesmo snapshot | No isolamento padrão do PostgreSQL, cada instrução já tinha o próprio snapshot, então nada muda. No SQLite, a transação dava uma visão única. Inicie uma com [`Isolation = IsolationLevel.RepeatableRead`](#várias-leituras-de-um-mesmo-momento-e-só-leitura), que dá uma visão única nos dois. |
