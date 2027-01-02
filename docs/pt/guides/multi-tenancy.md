# Multi-tenancy com valores de sessão e policies

**O SQLite não isola tenants.** Um schema com `postgres::policy` roda no SQLite, e toda sessão ali lê e grava as linhas de todos os tenants. Só o PostgreSQL faz valer uma policy. Se outros bancos nunca podem rodar sem ela, escreva `policy`, que o SQLite recusa: um projeto cujo `GoodbDatabases` seja só `Sqlite` não faz build com ela (`ORM696`).

## O schema

```goql
module school

session tenant_id: Uuid

trait TenantOwned {
  tenant_id: Uuid @default(session.tenant_id)

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}

entity Student extending TenantOwned {
  id: Uuid @primary
  name: String
}
```

- `session tenant_id: Uuid` declara um valor que uma sessão guarda. A setting do banco é `school.tenant_id`; `@setting("app.tenant_id")` depois do tipo nomeia outra, para um banco que já tem policies desse tipo. O tipo é um tipo de valor, sem `?`.
- `session.tenant_id` o lê, em `policy`, `@default` e units.
- `postgres::policy(condition)` vale apenas no PostgreSQL. `policy(condition)` precisa valer em todos os bancos. A condição é o que `check` aceita, mais `session.name`, e lê pelo menos um valor de sessão. `name:` fixa o nome da policy.
- Uma policy fica no bloco `rules` de uma `entity`, de uma `abstract entity` ou de um `trait`. Ela rege leituras e escritas.
- Todas as policies sem [`to:`](#uma-role-que-atende-todos-os-tenants) que uma entidade declara ou herda formam **uma** única policy, unidas com `AND`: uma segunda restringe.

<!-- example:define tenant_session goql
module school;

session tenant_id: Uuid;
-->

<!-- example:define tenant_owned goql
module school;

session tenant_id: Uuid;

trait TenantOwned {
  tenant_id: Uuid @default(session.tenant_id);

  rules {
    postgres::policy(tenant_id == session.tenant_id);
  }
}
-->

<!-- example:uses tenant_owned -->
```goql
session clearance: Int

entity Secret extending TenantOwned {   // its own tenant, and no higher than its clearance
  id: Int @primary
  level: Int

  rules {
    postgres::policy(level <= session.clearance)
  }
}
```

## O programa

O gerador escreve um record para os valores de sessão de cada módulo, com todas as propriedades `required`:

```csharp
var sessions = GoodbPostgres.CreateSessionFactory(applicationConnectionString);

await using var session = await sessions.OpenSessionAsync(new SchoolSessionValues { TenantId = tenant });
var students = session.ListStudents(); // the students of this tenant
```

Obtenha o tenant a partir do que você autenticou, nunca do que a requisição diz sobre si mesma. Os valores permanecem durante a vida da sessão; abra outra sessão para outro tenant. Um programa com valores de sessão em vários módulos passa uma lista de records.

Módulos de um mesmo banco podem ler a mesma setting: declare `session tenant_id: Uuid @setting("app.tenant_id")` em cada um, com o mesmo tipo. O `OpenSessionAsync` então recusa dois records que deem a ela valores diferentes.

Uma sessão sem valores **lança**, antes de enviar qualquer coisa, em uma unit que toca uma entidade com policy ou usa `session.`, e no `GetAsync` de uma entidade dessas. Ela não dá um resultado vazio.

Os valores são enviados como `set_config(name, value, true)` antes de cada instrução, no mesmo lote. Eles duram apenas essa transação, então nada fica em uma conexão do pool, inclusive atrás do PgBouncer em modo de transação.

Uma aplicação que mantém a própria conexão, e já define esses valores por conta própria, os entrega à [sessão sobre essa conexão](#sobre-uma-conexão-que-define-os-valores-por-conta-própria).

Um tenant pode ser guardado em uma coluna de [outro tipo](custom-types-and-database-features.md#tipos-de-coluna), como `tenant_id: Uuid @postgres::column_type("varchar(36)") @default(session.tenant_id)`: o valor de sessão continua sendo um `Uuid`, e o Goodb faz o cast onde ele encontra a coluna.

Um `insert` que omite um membro com `@default(session.name)` grava o valor da sessão. Uma chave de outro tenant, dada a uma referência que compartilha o tenant, lança `SharedPartMismatchException` antes de enviar qualquer coisa. O mesmo faz um `update` cujo `where` diz o tenant (`where p.tenant_id == session.tenant_id && p.id == id`). Uma policy não conta: um `update` que não diz o tenant só pode comparar a chave com a linha, então a instrução lança a mesma exceção, e [a transação dela acabou](shapes-joins-and-subqueries.md#uma-chave-de-outro-dono).

### O tenant na chave

O tenant pode encabeçar uma chave de vários membros e ainda assim ser deixado para a sessão:

<!-- example:uses tenant_session -->
```goql
entity Operation {
  tenant_id: Uuid @default(session.tenant_id)
  id: Uuid
  name: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    primary(tenant_id, id)
  }
}
```

Um `insert` grava `id` e `name`; o tenant é o da sessão, e um que a unit grave prevalece. O que a mutation retorna, e um binding `with` dela, guardam a chave inteira. `matched by o.tenant_id, o.id` encontra a linha do tenant, e uma referência que compartilha a parte (`operation: Operation by (tenant_id shared, id)`) compara a chave dela com a sessão. `GetAsync` recebe a chave inteira do chamador: `session.GetAsync(new OperationKey(tenant, id))`. Uma chave de um só membro não aceita valor de sessão (`ORM156`), já que todas as linhas de uma sessão o teriam.

## Sobre uma conexão que define os valores por conta própria

Um banco que já mantém os tenants separados por row level security, usado por um programa que define as settings nas próprias transações, pode usar o Goodb junto do acesso a dados atual. Entregue à [sessão sobre a sua conexão](sessions-and-transactions.md#em-uma-transação-que-já-está-aberta) os valores que você define:

```csharp
await using var transaction = await connection.BeginTransactionAsync();
await SetTenantAsync(connection, transaction, tenant); // yours: set_config('school.tenant_id', …, true)

await using var session = GoodbPostgres.CreateSession(
    connection, transaction, new SchoolSessionValues { TenantId = tenant });
```

O Goodb **não grava nenhum deles**. Antes de cada instrução que depende deles, uma sobre uma tabela com policy ou de uma unit que lê `session.`, ele lê `current_setting(name, true)` de **todo** valor da sessão e compara com o que você deu. Um que esteja ausente, vazio ou diferente lança `InvalidOperationException` antes de a instrução rodar. A mensagem cita a setting e não mostra nenhum valor, e a sua transação continua.

- **Isso não custa nenhuma ida ao banco.** A comparação viaja na frente da instrução, no mesmo lote e dentro de um savepoint que é liberado antes de a instrução rodar. Só uma recusa leva mais, para desfazer o savepoint e dizer o que está errado.
- Nada é lembrado entre chamadas: você pode mudar uma setting, ou fazer rollback de um savepoint que restaura a anterior, a qualquer momento. As instruções de uma mutation que viajam juntas são comparadas uma vez, antes da primeira, e nenhuma roda quando os valores são recusados.
- Os valores são parâmetros dessa comparação, então um servidor que registra em log os parâmetros de toda instrução os registra ali, como faz com o seu próprio `set_config`. Uma recusa é um erro no log do servidor, que também os contém onde `log_parameter_max_length_on_error` não é `0`.
- Uma transação é obrigatória (`ArgumentException` sem uma), já que um valor definido para ela some fora dela. Um valor definido para a conexão inteira (`set_config(…, false)`) é aceito quando é igual, como a sua policy o lê.
- A role é verificada como em qualquer sessão. Uma sessão sobre uma conexão a consulta uma vez por tabela, com a primeira instrução que a lê, então um `SET ROLE` posterior não é visto por essa sessão: abra outra.
- Um SQL seu enviado pela sessão não é comparado, nem uma instrução que não toca nenhuma tabela com policy em uma unit que não lê nenhum valor de sessão.
- **O Goodb não vê o que o banco alcança por conta própria.** Uma `function` que uma unit chama, uma [`external view`](custom-types-and-database-features.md#views-externas) ou um trigger podem ler uma tabela com policy: as policies dela então se aplicam ao que você definiu, e nada é comparado.
- **A policy do schema precisa estar na tabela.** A verificação da role a procura pelo nome e pelo comentário que o Goodb grava, então uma policy que você escreveu à mão não é ela. Execute para a tabela as instruções da policy que o `goodb migration script` fornece. Uma policy permissiva sua deixada ao lado também é recusada, já que o PostgreSQL uniria as duas com `OR`: remova-a, ou torne-a restritiva.

Os textos são comparados como estão. Defina cada valor na forma que o Goodb escreve; outra forma do mesmo valor, como um `Uuid` em maiúsculas, é recusada.

| Tipo | Forma | Exemplo |
| --- | --- | --- |
| `String` | como está | `acme` |
| `Char` | o caractere | `a` |
| `Bool` | `true` ou `false` | `true` |
| `Byte` `Short` `Int` `Long` | invariante, sem separadores | `-42` |
| `Float` `Double` | round-trip do .NET (`R`), invariante | `1.5`, `1E+20` |
| `Decimal` | invariante, com a escala do valor dado | `1.50` |
| `Uuid` | minúsculas, com hífens | `0199c1a0-1111-7000-8000-000000000abc` |
| `Date` | `yyyy-MM-dd` | `2026-12-27` |
| `Time` | `HH:mm:ss.ffffff` | `08:05:00.000000` |
| `DateTime` | UTC, `yyyy-MM-ddTHH:mm:ss.ffffffZ` | `2026-12-27T08:05:00.000000Z` |
| `LocalDateTime` | `yyyy-MM-ddTHH:mm:ss.ffffff` | `2026-12-27T08:05:00.000000` |

Um `scalar` ou `alias` tem a forma do seu tipo, e um scalar com `@csharp`, a do que o converter dele entrega ao banco.

No SQLite nada é comparado e nada é isolado: uma unit faz o bind do valor que lê.

## As roles

Um superusuário, uma role com `BYPASSRLS` e **o dono de uma tabela** não são contidos por uma policy. Use duas roles:

- uma que é dona das tabelas e aplica o schema ou as migrations;
- uma com a qual a aplicação se conecta.

```sql
CREATE ROLE app LOGIN PASSWORD '…' NOSUPERUSER NOBYPASSRLS;
GRANT USAGE ON SCHEMA school TO app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA school TO app;
ALTER DEFAULT PRIVILEGES IN SCHEMA school GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app; -- tables to come
```

Execute `ALTER DEFAULT PRIVILEGES` como a role que vai criar as tabelas. Não conceda `TRUNCATE`: policies não se aplicam a ele.

O primeiro uso de uma entidade com policy em um data source consulta o banco e **lança** quando a role não é contida, quando a tabela não tem uma policy com o nome esperado, quando essa policy não é a do schema, quando uma policy de um `to:` está faltando ou é para outras roles, ou quando outra policy permissiva da tabela, que o schema não declara com `to:`, se aplica à role (o PostgreSQL as uniria com `OR`). O Goodb reconhece a própria policy pelo comentário que grava nela, que contém a condição: depois de mudar a condição, faça a migration, ou o programa se recusa a rodar. Ele não compara a expressão que o banco guarda, então um `ALTER POLICY` manual que mantém o comentário não é percebido. Uma resposta positiva é mantida durante a vida do data source: uma policy removida depois, ou uma role que recebe `BYPASSRLS` depois, não é percebida até o programa iniciar de novo.

A recusa de uma role que nenhuma policy contém pode ser desligada, para uma ferramenta que precisa ver todos os tenants:

```csharp
var sessions = GoodbPostgres.CreateSessionFactory(
    ownerConnectionString,
    new PostgreSqlOptions { DangerouslyAllowRoleThatBypassesPolicies = true });
```

### Contendo o dono também (`force: true`)

Onde a aplicação se conecta como dona das próprias tabelas (uma role com `NOSUPERUSER NOBYPASSRLS`), ou onde a defesa em profundidade exige que o dono também seja contido pela policy, acrescente `force: true` a uma `postgres::policy` geral:

<!-- example:uses tenant_session -->
```goql
entity Venue {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)
  name: String

  rules {
    postgres::policy(tenant_id == session.tenant_id, force: true)
  }
}
```

- O Goodb emite `ALTER TABLE … FORCE ROW LEVEL SECURITY` junto com `ENABLE ROW LEVEL SECURITY`. O PostgreSQL então submete o dono da tabela à policy, e a sessão do Goodb aceita esse dono (sem `DangerouslyAllowRoleThatBypassesPolicies`).
- Superusuários e roles com `BYPASSRLS` continuam nunca sendo contidos e continuam sendo recusados.
- `force:` aceita só `true`, em `postgres::policy` sem `to:` (`ORM583` em `policy`, com `to:` ou com qualquer outro valor, como `false`).
- É herdado de uma `abstract entity` ou `trait` e pela tabela de uma coleção (`table:`), assim como a policy. Um filho não pode tirá-lo. `status`, `apply` e `baseline` verificam `FORCE ROW LEVEL SECURITY` também em cada tabela de coleção de uma entidade forçada, citando toda tabela cujo `FORCE` está desligado.
- Policies `to:` e `for:` podem ficar ao lado de uma policy geral forçada: como a policy geral é `FOR ALL`, o dono com valores de sessão mantém os quatro comandos (`select`, `insert`, `update`, `delete`), enquanto sem valores de sessão ele é regido, comando a comando, por qualquer role de `to:` cujos privilégios ele tenha.
- Chaves estrangeiras e constraints unique continuam sendo verificadas pelo PostgreSQL em todas as linhas, ignorando RLS.
- No SQLite, `force: true` não faz nada, como toda `postgres::policy`.
- Toda migration do PostgreSQL com uma instrução de dados, preenchimento de coluna, coluna adicionada com `@default(f())`, check em SQL (`language: "sql"`) ou bloco `sql` roda com `SET LOCAL row_security = off` (ou `SET row_security = off` em uma migration `without transaction`), então o PostgreSQL falha de forma explícita (`42501`) em vez de ver zero linhas em silêncio: para um bloco `sql` que toca uma tabela forçada, para uma instrução que alcança uma tabela cujo `FORCE` não está declarado no schema, para um migrador que não é o dono da tabela nem tem `BYPASSRLS` sobre qualquer tabela com policy (com ou sem `force: true`) e para um bloco `sql` antigo que faz `SET ROLE` para uma role dessas e grava. Faça a migration como o dono da tabela ou como uma role com `BYPASSRLS`; um `SET [LOCAL] row_security = on` dentro de um bloco `postgres::sql` dura até o fim daquele bloco, depois do qual o Goodb restaura `row_security = off` antes da próxima mudança, tanto no `apply` quanto no `script` (com ou sem transação). Os próprios preenchimentos, adições de chaves estrangeiras e instruções de dados `.goml` do Goodb sobre tabelas forçadas declaradas suspendem e restauram o `FORCE` condicionalmente dentro da transação da migration, apenas onde `relforcerowsecurity` é verdadeiro e a role não ignora RLS, mantendo o estado anterior no commit e no rollback.

## Uma role que atende todos os tenants

Uma tabela de mensagens de saída (um outbox) guarda as mensagens de todos os tenants. A aplicação grava e lê as do seu tenant; um dispatcher, um processo que se conecta com uma role própria, envia todas:

```goql
module school

session tenant_id: Uuid

entity Message {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)
  body: String
  sent: Bool

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    postgres::policy(true, to: "dispatcher", name: "dispatcher_all")
  }
}

query pending_messages(count: Int) {
  from m in Message
  where m.sent == false
  order by m.id
  take count
  lock m to delete skip locked
  select m
}
```

```sql
CREATE ROLE dispatcher LOGIN PASSWORD '…' NOSUPERUSER NOBYPASSRLS;
GRANT USAGE ON SCHEMA school TO dispatcher;
GRANT SELECT, UPDATE ON school.message TO dispatcher;
```

O Goodb não cria nenhuma role nem dá nenhum `GRANT`. A role precisa existir antes do `migration apply` ou do `EnsureCreatedAsync` (`ORM523`). O dispatcher não precisa de valores de sessão:

```csharp
await using var session = await dispatcherSessions.OpenSessionAsync();
await using var transaction = await session.BeginTransactionAsync();

foreach (var message in await session.PendingMessages(20))
{
    // send it
}
```

- `to:` nomeia uma role ou várias (`to: ("relay", "dispatcher")`), somente com `postgres::policy`. Uma entidade com uma policy dessas também precisa de uma sem `to:`, ou as outras roles não leriam nada.
- **Uma policy com `to:` acrescenta linhas, e nunca tira nenhuma.** O PostgreSQL une policies permissivas com `OR`, e a policy sem `to:` vale para toda role. Um dispatcher com `to:` `level > 2` e uma sessão de um tenant lê as linhas de nível 3 para cima, e as do tenant.
- Uma sessão sem valores passa para uma role cuja policy de `to:` não lê nenhum `session.`. Uma role cuja policy de `to:` lê um informa os seus valores, como a aplicação faz. O que uma unit lê por si mesma como `session.x`, incluindo um `@default(session.x)`, continua precisando deles.
- Uma role tem a policy quando **tem os privilégios** da role de `to:`: a própria role, uma role que herda dela, ou um membro depois de `SET ROLE`. **Nunca conceda a role do dispatcher à role da aplicação**: a aplicação leria todos os tenants.
- Onde o tenant é uma referência a uma entidade com policy própria, o dispatcher lê a chave dela (`j.tenant.id`) sem uma policy com `to:` nessa entidade: a chave está na linha. Para o nome, ou qualquer outro membro, essa entidade também precisa da policy.
- A role é consultada com cada instrução que uma sessão dessas envia, no mesmo lote, então `SET ROLE` e `RESET ROLE` em uma conexão do pool são acompanhados. Uma tabela já verificada não custa nenhuma ida ao banco a mais. As outras verificações de uma tabela são feitas uma vez por data source, então dê a cada role o seu.
- O `create` escreve como comentário uma policy `to:` que é adicionada a uma tabela: ela amplia o acesso, então uma pessoa decide. Uma tabela nova é escrita com todas as suas policies.

### Uma policy para um único comando

Um job que apaga linhas antigas de todos os tenants precisa lê-las e apagá-las, e não pode gravar nenhuma. `for:` dá a uma policy um único comando do banco:

```goql
module school

session tenant_id: Uuid

entity Message {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)
  body: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    postgres::policy(true, to: "janitor", for: "select", name: "janitor_read")
    postgres::policy(true, to: "janitor", for: "delete", name: "janitor_delete")
  }
}

mutation forget_message(id: Uuid) {
  delete Message m
  where m.id == id
}
```

- `for:` aceita um entre `"select"`, `"insert"`, `"update"`, `"delete"`, e precisa de `to:`. A policy sem `to:` é o que mantém cada role separada, em todo comando. Dois comandos são duas policies, cada uma com o próprio `name:`.
- Sem `name:`, o nome é `{table}_{roles}_{command}_policy`.
- **Uma instrução precisa de todos os comandos que o PostgreSQL aplica a ela**, e uma sessão sem valores só passa quando a role tem, para cada um, uma policy que não lê nenhum valor de sessão:

| A unit | A role precisa de |
| --- | --- |
| uma query, `GetAsync` | `select` |
| `lock … to …`, nas tabelas bloqueadas | `select`, `update` |
| `insert`, também com `else discard` ou `else keep` | `insert`, `select` (a linha é retornada) |
| `insert … else update` e `update … matched by … else insert` | `insert`, `select`, `update`, também quando nenhuma linha conflita |
| `update` | `update`, `select` (o `where` dele lê) |
| `delete` | `delete`, `select` |
| uma tabela que a unit lê e não grava | `select` |

Sem um deles, o PostgreSQL muitas vezes não tocaria nenhuma linha e não diria nada, então a unit é recusada, com o comando que está faltando. O janitor acima executa `forget_message`, e um `update` dele é recusado. Com os valores de um tenant, o janitor grava as linhas daquele tenant, como qualquer role.

## Tabelas, referências e valores únicos

`EnsureCreatedAsync` cria cada tabela e a policy dela em uma única transação. Ele não adiciona policy a uma tabela que já existe.

Uma query que [bloqueia linhas](shapes-joins-and-subqueries.md#locks-de-linha) obtém aquelas que também passam pelas policies de `update`. A policy do Goodb vale para todo comando, então isso só difere onde o banco tem outra.

Uma unit que lê [apenas a chave de uma referência](shapes-joins-and-subqueries.md#a-chave-de-uma-referência) não faz join com o alvo dela, então a policy do alvo não filtra nada ali: a policy da entidade que referencia é o que contém as linhas dela.

Uma [coleção com tabela própria](references-and-collections.md#coleções-com-tabela-própria) de uma entidade com policy também tem uma policy, que alcança um item apenas onde a linha do dono está. A role da aplicação precisa das mesmas permissões nessas tabelas que na do dono, e, com `schema:`, também de `USAGE` naquele schema. Uma entidade com uma policy `for:` não aceita uma coleção dessas (`ORM552`).

O PostgreSQL verifica chaves estrangeiras **sem** policies. Uma referência a uma entidade com policy só pelo id dela permite que um tenant aponte para uma linha de outro. Coloque o tenant na referência e na chave que ela referencia:

<!-- example:uses tenant_owned -->
```goql
entity Student extending TenantOwned {
  id: Uuid @primary

  rules {
    unique(tenant_id, id)
  }
}

entity Mark extending TenantOwned {
  id: Uuid @primary
  student: Student by (tenant_id shared, id)
}
```

O tenant pode ser ele mesmo uma referência, e parte da chave. A policy cita a referência, que vale pela chave que ela guarda; `shop.id` não é aceito ali:

<!-- example:goql
session shop_id: Uuid;

entity Shop {
  id: Uuid @primary;
}
-->
```goql
entity Shelf {
  shop: Shop
  id: Uuid

  rules {
    postgres::policy(shop == session.shop_id)
    primary(shop, id)
  }
}
```

O build emite um warning sobre uma referência sem elas (`ORM360`). Ele avisa sobre uma constraint `unique` sem as colunas que a policy compara (`ORM361`): um insert recusado revelaria que o valor existe em outro tenant. Uma referência que compartilha o tenant contém a coluna dele, então um `unique` sobre essa referência a tem. O mesmo vale para o `per:` de um [`postgres::no_overlap`](types-and-constraints.md#períodos-que-não-se-sobrepõem). Apenas `member == session.name`, sozinho ou unido por `&&`, conta como comparação de um membro.

#### Um valor que é único entre todos os tenants

Alguns valores são únicos entre todos os tenants de propósito, pois dizem qual é o tenant: um subdomínio, o e-mail de um login, o hash de um token. `across_tenants: true` diz isso, e desliga o `ORM361` só para aquela regra:

```goql
session tenant_id: Uuid

entity Storefront {
  id: Uuid @primary
  tenant_id: Uuid
  subdomain: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
    unique(subdomain, across_tenants: true)
  }
}
```

- Não muda o SQL, nem o nome, nem o `matched by`, e o `goodb migration create` não vê mudança quando a palavra entra ou sai. Uma migration não a tem.
- Um `unique` de qualquer forma e um `postgres::no_overlap` a aceitam, em `rules`. Um membro com `@unique` que tem essa intenção é escrito lá.
- É um erro onde não há do que avisar (`ORM706`): em uma entidade sem policy, e em uma regra que tem o membro que a policy compara. `across_tenants: false` é recusado (`ORM109`): deixe a palavra de fora.
- Uma regra de um trait ou de uma entidade abstrata é julgada em cada entidade que a herda. Onde só algumas delas têm policy, escreva a regra em cada entidade.

### Um índice sobre uma chamada

Para uma role que uma policy restringe, o PostgreSQL avalia a policy antes de qualquer função que não seja `LEAKPROOF`, e `lower`, `upper`, `trim`, `length` e a maioria das funções não são. Por isso [um índice sobre uma chamada](types-and-constraints.md#um-índice-sobre-uma-função), como `index(tenant_id, lower(email))`, não é pesquisado pela chamada: `where lower(a.email) == lower(email)` lê todas as linhas do tenant e as filtra. O resultado está certo, e um `unique` com a chamada continua recusando o segundo valor. O build não avisa sobre isso.

`??` não parece uma chamada e está no mesmo caso: com `index(tenant_id, moment)` sobre um [membro calculado](types-and-constraints.md#um-índice-sobre-um-membro-calculado) `moment { this.sent_at ?? this.created_at }`, nem `where p.moment in moments` nem `where p.moment >= day` é pesquisado por `moment` para essa role. Os dois leem todas as linhas do tenant. O índice continua dando `order by p.moment`: com um `take`, só as primeiras linhas são lidas.

Deixe a tabela guardar o valor, com [`@stored`](types-and-constraints.md#um-membro-calculado-que-a-tabela-guarda), e crie o índice sobre esse membro. Ele é uma coluna, então a policy e a busca estão as duas no índice, e só as linhas que ela encontra são lidas:

<!-- example:uses tenant_owned -->
<!-- example:allow-warning ORM066 -->
```goql
entity Account extending TenantOwned {
  id: Uuid @primary
  email: String

  rules {
    unique(tenant_id, email_key)
  }
}

extension Account {
  email_key @stored { lower(this.email) }
}

mutation add_account(id: Uuid, email: String) {
  insert Account a { a.id = id; a.email = email }
}

query account_by_email(email: String) {
  from a in Account
  where a.email_key == lower(email)
  select a
}
```

Onde o banco não consegue calcular uma coluna a partir do valor, como com uma função que não é `IMMUTABLE`, faça de `email_key` um membro da entidade. Toda mutation que escreve `email` precisa então escrevê-lo também.

## Migrations

O comando `goodb migration` escreve e aplica valores de sessão e policies:

- O `create` escreve o que restringe: uma tabela nova com a sua policy, uma policy adicionada a uma entidade, ou `force: true` ganho em uma policy existente.
- O `create` nunca remove nem altera uma policy, nem tira o `force: true`, por conta própria. Ele escreve isso como um comentário para você decidir.
- `remove postgres::policy(…)` (a não ser quando apenas se ganha `force: true`) é destrutivo: o `apply` precisa de `--allow-destructive`. Ganhar ou perder `force: true` emite somente `FORCE` / `NO FORCE`, sem recriar a policy.
- O `apply` altera uma tabela e a policy dela em uma única transação, então nenhuma outra conexão vê uma sem a outra.
- `apply` (depois de rodar), `status` e `baseline` consultam no PostgreSQL as policies e o `relforcerowsecurity` das tabelas que as migrations aplicadas dão. Uma tabela sem a sua policy ou sem o `FORCE ROW LEVEL SECURITY` declarado é um warning do `apply` e do `baseline`, e `Diverged` no `status` (`ORM554`), que então termina com 1 (assim como `status --strict`). Uma tabela com um `FORCE` que o schema não declara não é tocada nem removida, e é informada como uma observação de aviso. O `mark` não verifica nada. Uma tabela dessas é recusada no primeiro uso da entidade. Uma policy escrita à mão que lê uma coluna que uma migration remove ou muda de tipo faz o `apply` falhar com o erro do PostgreSQL: o Goodb remove policies apenas pelos nomes das do schema.
- Os três também citam cada outra policy permissiva de uma tabela dessas, com as suas roles: o PostgreSQL as une com `OR`.
- Os três também avisam de uma tabela de uma entidade ou de uma coleção que tem row level security ligado enquanto nem o schema nem o banco têm uma policy para ela: uma role que não é dona dela não lê nenhuma linha, sem erro, e com `FORCE ROW LEVEL SECURITY` a dona também não lê nenhuma. É o que um `DROP POLICY` à mão deixa. O `status --strict` então termina com 1. O que fazer depende da tabela:
  - As linhas dela devem ficar separadas: declare uma `postgres::policy(…)` na entidade, ou na que é dona da coleção.
  - Ela está fechada de propósito: diga isso com uma policy à mão, `CREATE POLICY closed ON app.note USING (false);`. Uma tabela com uma policy que o schema não tem não é citada aqui.
  - Toda role com um grant pode ler todas as linhas dela: `ALTER TABLE app.note DISABLE ROW LEVEL SECURITY;`.

  Uma tabela cuja policy vem com uma migration pendente não é citada, pois o `apply` a cria. Uma `external entity` também não é citada.
- O `create` cria a policy de uma tabela que é adotada, e não apenas a menciona: [assumindo uma tabela com row level security](existing-databases.md#assumindo-uma-tabela-com-row-level-security).

## SQLite

| A entidade tem | O que acontece no SQLite |
| --- | --- |
| `policy` | aplicar o schema, aplicar a migration que traz a policy e executar uma unit sobre ela são recusados, com um erro que cita `postgres::policy` |
| `postgres::policy` | tudo roda, **sem o isolamento** |
| as duas | recusado, como com `policy` |

Um projeto cujo `GoodbDatabases` é só `Sqlite` é avisado de uma `policy` pelo build (`ORM696`), no lugar em que está escrita. Um projeto desses não tem isolamento pelo banco: compare o valor de sessão no `where` de cada unit.

`session.name` funciona em units e em `@default`: o valor da sessão é vinculado como parâmetro, e uma sessão sem valores lança. Uma coluna não tem default do banco para ele.

Testes que rodam no SQLite não provam nada sobre isolamento. Teste no PostgreSQL, com a role da aplicação e dois tenants.

## O que não é protegido

- **O dono das tabelas** (a menos que `force: true` esteja declarado), superusuários e roles com `BYPASSRLS`.
- **Uma role à qual foi concedida a role de uma policy `to:`**, e uma condição de `to:` mais ampla do que se pretendia.
- **Quem conseguir enviar SQL como a role da aplicação.** A policy confia no valor que a conexão define: esse SQL pode definir qualquer tenant. Uma SQL injection no seu próprio SQL é um caminho para todos os tenants.
- **SQL seu** (blocos `sql` de migrations, um driver usado ao lado do Goodb): uma instrução que não define nenhum valor não lê nenhuma linha de uma tabela com policy, e uma que define o valor errado lê as de outro tenant.
- **Chaves estrangeiras**: verificadas sem policies.
- **Valores de chaves unique e primárias**: um conflito revela que um valor existe, seja de quem for. Uma chave que o cliente escolhe pode ser sondada; UUIDs gerados tornam isso inútil. Com `else update … if`, uma chamada que encontra uma linha oculta falha (`42501`) quando a condição é satisfeita. Quando não é, versões menores anteriores do PostgreSQL (16.15 e 18.6, conforme medido) não dão nenhuma linha, então a condição também pode ser sondada; a 16.16 falha nesse caso também. A linha nunca é alterada. Coloque o tenant na chave para evitar os dois.
- **Views e funções** que rodam como o dono delas (`SECURITY DEFINER`, e views sem `security_invoker`) leem ignorando a policy. O `goodb migration status` avisa de uma `external view` que faz isso.
- **Views materializadas** guardam as linhas que o dono delas leu. Uma [view `@materialized`](queries.md#views-que-guardam-as-suas-linhas-materialized) sobre uma entidade com policy é recusada (`ORM688`), e uma sobre uma tabela que tem row level security no banco também (`ORM699`). Use uma `view`, cujas policies valem para quem lê. O que uma **função** lê não é procurado: uma `external view` que seleciona de uma função sua é aceita, leia a função o que ler, também onde ela é `SECURITY DEFINER` e lê uma tabela com row level security ignorando as policies dela. Um bloco `sql` que renomeia uma view materializada, ou a move para outro schema, a tira daquilo sobre o que uma migration pergunta; o `status` então diz que ela não está lá (`ORM691`).
- **Timing** e outros canais laterais: uma query pode demorar mais por causa de linhas que ela não retorna.
- **SQLite**, com `postgres::policy`.
