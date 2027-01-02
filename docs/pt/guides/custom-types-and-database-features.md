# Tipos em C# e recursos do banco

Mapeamento de tipos do C# com `@csharp`, nomes do banco e de colunas, tipos de coluna do PostgreSQL, schemas exclusivos do PostgreSQL, entidades e views externas, funções do banco de dados e extensões do PostgreSQL.

## Tipos próprios em C#

Um `scalar` pode nomear um tipo C# seu. O código gerado então tem esse tipo onde quer que tivesse o tipo da base. O banco não muda: a coluna, as constraints dela e as migrations são as da base.

<!-- example:csharp
using Goodb.Abstractions.Mapping;

namespace Domain
{
    public readonly record struct Email(string Value)
    {
        public static Email From(string value) => new(value);
    }

    public enum TicketState
    {
        Open,
        Closed,
    }
}

namespace App.Persistence
{
    public sealed class EmailConverter : IDatabaseConverter<Domain.Email, string>
    {
        public static Domain.Email FromDatabase(string value) => Domain.Email.From(value);
        public static string ToDatabase(Domain.Email value) => value.Value;
    }

    public sealed class StateConverter : IDatabaseConverter<Domain.TicketState, string>
    {
        public static Domain.TicketState FromDatabase(string value) => value == "closed" ? Domain.TicketState.Closed : Domain.TicketState.Open;
        public static string ToDatabase(Domain.TicketState value) => value == Domain.TicketState.Closed ? "closed" : "open";
    }

    public readonly record struct Code(string Value) : IDatabaseConverter<Code, string>
    {
        public static Code FromDatabase(string value) => new(value);
        public static string ToDatabase(Code value) => value.Value;
    }
}
-->
```goodbql
scalar Email extending String @csharp("Domain.Email", converter: "App.Persistence.EmailConverter")
scalar State extending String @one_of("open", "closed") @csharp("Domain.TicketState", converter: "App.Persistence.StateConverter")
scalar Code extending String @max_length(3) @csharp("App.Persistence.Code")   # the type is its own converter
```

O primeiro argumento nomeia o tipo, e `converter:` a classe que o converte; sem `converter:`, o próprio tipo se converte. Os dois são nomes completos de tipos C#, sem `global::`, argumentos de tipo nem `?` (`ORM395`). O tipo de valor precisa de pelo menos a acessibilidade dos tipos gerados (`public`, ou `internal` sob `<GoodbAccessibility>internal</GoodbAccessibility>`), enquanto uma classe `converter:` separada pode ser `internal` no mesmo assembly (ou visível por `InternalsVisibleTo`) em qualquer das duas acessibilidades. `@csharp` vai apenas em um `scalar`, sem banco antes dele.

O converter implementa `IDatabaseConverter<TValue, TDatabase>` de `Goodb.Abstractions.Mapping`, em que `TDatabase` é o tipo C# da base na tabela de [Tipos de valor](schema-basics.md#tipos-de-valor):

```csharp
using Goodb.Abstractions.Mapping;

namespace App.Persistence;

public sealed class EmailConverter : IDatabaseConverter<Domain.Email, string>
{
    public static Domain.Email FromDatabase(string value) => Domain.Email.From(value);

    public static string ToDatabase(Domain.Email value) => value.Value;
}
```

- A interface é exigida. Um tipo que não a implementa, ou a implementa para outro par de tipos, é `CS0311` do compilador C#, que o cita. Uma `static class` não pode implementar uma interface: escreva uma `sealed class`.
- O converter pode ficar junto da persistência, de modo que o projeto do seu domínio não precise de referência ao Goodb.
- O código gerado chama `FromDatabase` e `ToDatabase` diretamente, sem reflection nem boxing. Ele os chama pelo nome no converter, então eles são membros públicos dele, como acima, e não implementações explícitas da interface.
- Os dois são puros: a mesma entrada dá a mesma saída, e nada mais acontece. Um valor pode ser convertido mais de uma vez.
- Um `enum` do usuário é um tipo como outro qualquer, como `State` acima: o converter dele diz a palavra com a qual cada valor é armazenado.

### Onde o tipo é usado

Membros do scalar têm o seu tipo em entidades, chaves e chaves estrangeiras, no tipo de chave de uma chave composta, em resultados, shapes, records de `into`, `returning`, bindings `with`, `let` e no valor de `min` e `max`. Um opcional é `Email?`, para uma classe e para uma struct, e null nunca chega ao converter. O que um binding `with` guarda só é opcional onde o membro que ele retorna é.

Uma unit de qualquer arquivo do módulo declara um parâmetro com o nome do scalar (ou um alias dele), e ele tem então o seu tipo: `email: Email`, `email: Email? = null`, `ids: List<Email>`. Uma lista não contém null: um é recusado quando a instrução é vinculada. Um parâmetro declarado com a base, como `email: String`, continua sendo um `string` e é vinculado como está.

Um valor de sessão declarado com o scalar (`session tenant: TenantId`) tem o seu tipo no record que abre uma sessão e no que uma unit seleciona. Um item de um `Map` de entidades tem os tipos dos membros dele. Uma coleção lida de uma entidade, como `Set<String>(from: Contact, value: email)`, guarda valores da base com que é declarada.

`@csharp` e `@postgres::column_type` vão em um mesmo scalar: o converter dá o valor da base, e o SQL faz o cast dele para o tipo da coluna.

No banco, tudo é o da base: comparações, ordenação, checks, defaults e os literais de uma unit (`where t.state == "open"`). O que é calculado, como aritmética, uma função de texto, `sum`, `average` ou uma função do banco, tem o tipo da base. `??` e um condicional mantêm o seu tipo quando cada valor é desse tipo ou um literal, e o resultado continua sendo da base. Com um literal além dela, como em `u.level ?? 3000000000`, em que `Level` é sobre `Int`, o resultado é um `long`, e não um `Level`.

### O que o seu tipo precisa fazer

- Um tipo que é chave, elemento de um `Set` ou chave de um `Map` compara com `Equals` e `GetHashCode`, então precisa ter igualdade por valor, como um `record` tem. Uma classe que compara por referência faz duas entidades de uma mesma linha serem diferentes.
- O que `FromDatabase` ou `ToDatabase` lança chega ao chamador como é. Um valor na tabela que o seu tipo recusa, como um que outro programa gravou, lança quando é lido.

### O que é recusado

| Número | O quê |
| --- | --- |
| `ORM395` | Um nome de `@csharp` que não é um nome C# qualificado. |
| `ORM396` | Uma coleção de valores (membro ou parâmetro) cujo elemento ou chave é um scalar com `@csharp`. |
| `ORM397` | Um scalar declarado por vários arquivos de um módulo, que não concordam na base, no tipo C# ou no converter. |
| `ORM398` | Um parâmetro de um scalar de um inteiro com `@csharp` depois de `skip` ou `take`. |

O build não procura os tipos, e tampouco o language server: ele não diz nada sobre um tipo que não existe. O compilador C# diz.

### Chaves de um tipo próprio

A coluna de uma chave do seu tipo é a da base do scalar, então o banco a preenche como preenche qualquer outra: diga o tipo da coluna pelo que o scalar estende.

<!-- example:csharp
using Goodb.Abstractions.Mapping;

namespace Domain
{
    public readonly record struct UserId(long Number)
    {
        public static UserId From(long value) => new(value);
    }
}

namespace App
{
    public sealed class UserIdConverter : IDatabaseConverter<Domain.UserId, long>
    {
        public static Domain.UserId FromDatabase(long value) => Domain.UserId.From(value);
        public static long ToDatabase(Domain.UserId value) => value.Number;
    }
}
-->
```goodbql
scalar UserId extending Long @csharp("Domain.UserId", converter: "App.UserIdConverter")

entity User { id: UserId @primary @generated; name: String }
entity Badge { id: Long @primary @generated; owner: User }

mutation add_user(name: String) { insert User u { u.name = name } }
mutation import_user(id: UserId, name: String) { insert User u { overwrite u.id = id; u.name = name } }
mutation add_badge(owner: User) { insert Badge b { b.owner = owner } }
query badges_of(owner: User) { from b in Badge where b.owner == owner select b }
```

`UserId` é seu. Ele não precisa se parecer com o que é armazenado: `usr_42` sobre o número 42 funciona, já que o converter diz isso.

```csharp
public sealed class UserIdConverter : IDatabaseConverter<Domain.UserId, long>
{
    public static Domain.UserId FromDatabase(long value) => Domain.UserId.From(value);

    public static long ToDatabase(Domain.UserId value) => value.Number;
}
```

| | No banco | No C# |
| --- | --- | --- |
| `User.id` | `bigint GENERATED ALWAYS AS IDENTITY`; `INTEGER PRIMARY KEY` no SQLite | `Domain.UserId` |
| `Badge.id` | o mesmo | `long` |
| `Badge.owner` | `owner_id`, `bigint` (`INTEGER` no SQLite) | `Owner`, um `UserKey` (que envolve `Domain.UserId`) |

- `add_user` dá o `User` inteiro, como todo `insert` sem `returning`, e o `Id` dele é um `Domain.UserId`. `returning u.id` dá só o `Domain.UserId`.
- Um binding `with` guarda a chave gerada, que um `insert` posterior recebe: `with user = (insert User u { u.name = name }) insert Badge b { b.owner = user }`.
- `matched by … else` e `returning` funcionam como com uma chave da linguagem.
- `session.GetAsync(new UserKey(id))` recebe um `UserKey` (cujo `Id` é `Domain.UserId`) e infere `User`. Passar um número cru ou a chave de outra entidade é um erro de compilação.
- `overwrite` grava uma chave que já existe. No PostgreSQL, isso não avança a sequence: [veja o que fazer depois de uma importação](mutations.md#sobrescrevendo-um-valor-preenchido).
- [`b.owner == owner`](shapes-joins-and-subqueries.md#uma-referência-comparada-com-a-sua-chave) compara a chave estrangeira.

Duas coisas não são possíveis:

- **`@generated` sobre um `String` ou um `Uuid`** é `ORM155`: só `Short`, `Int` e `Long` são preenchidos pelo banco. Forneça você mesmo uma chave dessas.
- **Um tipo C# de várias colunas.** Um scalar é uma coluna. Para uma chave de várias, declare uma [chave composta](references-and-collections.md#referências-a-uma-chave-composta): cada uma das partes pode ter um tipo seu.

## Nomes no banco

Um módulo é um schema do banco, uma entidade, uma tabela, e um membro, uma coluna. Os nomes são o `snake_case` dos nomes em GoodbQL (veja [nomes](naming-and-generated-code.md)).

- `@table("…")` antes de uma entidade nomeia a tabela dela, como escrito: `@table("recent_posts") entity RecentPost { … }`.
- `@column("…")` depois do tipo de um membro nomeia a coluna dele, como escrito: `email: String @column("email_address")`, ou em uma referência simples `writer: User @column("author_ref")`, em que nenhum `_id` é acrescentado. Sem ele, a coluna de uma referência é `<reference>_id`. O membro em C# é `Writer` (um `UserKey`) de qualquer forma. Uma coleção não tem coluna, então uma annotation ali é um erro de build (`ORM036`), assim como dois membros que chegam a uma mesma coluna (`ORM013`), ignorando maiúsculas e minúsculas das letras ASCII, como o SQLite faz.

Quando `@column` muda o nome de uma coluna de um membro que uma migration já registrou, o `migration create` escreve um `alter` do membro, que renomeia a coluna e mantém os valores.

Um `unique` ou um `check` no bloco `rules` de uma entidade cita uma referência pelo nome do membro, como `unique(writer, title)`, e ela vale pela coluna dela, chame-se como for.

No PostgreSQL, a tabela fica no schema do módulo: `"app"."user"`, ou `"app"."recent_posts"`. No SQLite, `@table("…")` é o nome inteiro da tabela: `"recent_posts"`.

O schema também pode ser nomeado, como escrito: `module sales @schema("public");` para as tabelas do módulo, e `@table("tb_customers", schema: "legacy")` para uma tabela. O namespace C# continua vindo do nome do módulo. Veja [bancos existentes](existing-databases.md#schemas). Para uma tabela que muda de schema, o `migration create` escreve um `alter` da entidade, que move a tabela com as suas linhas.

### Nomes de tabela no SQLite

O SQLite não tem schemas, então, sem `@table("…")`, o schema do módulo faz parte do nome da tabela, antes de um ponto: `"app.user"`. Um nome de módulo não contém ponto, então o primeiro sempre separa os dois, a menos que `@schema("…")` tenha dado ao módulo um schema com um ponto. SQL escrito à mão precisa das aspas, ou o SQLite lê `app.user` como a tabela `user` de um banco chamado `app`:

```sql
SELECT * FROM "app.user";
```

O SQLite ignora maiúsculas e minúsculas das letras ASCII em um nome, com ou sem aspas, então duas entidades cujos nomes diferem só nisso são uma única tabela ali: um erro de build (`ORM013`). O mesmo vale para duas entidades de módulos diferentes com o mesmo nome em `@table("…")`, que o PostgreSQL manteria separadas. Um [schema que roda só no PostgreSQL](#um-schema-que-roda-só-no-postgresql) também as mantém separadas.

#### Bancos criados por versões anteriores

Versões anteriores nomeavam a tabela `{module}_{entity}`, como `app_user`, com o nome de `@table("…")` no lugar da entidade, como `app_recent_posts`. Renomeie cada tabela antes que a nova versão abra o banco:

```sql
ALTER TABLE "app_user" RENAME TO "app.user";
ALTER TABLE "app_recent_posts" RENAME TO "recent_posts";
```

O SQLite faz as chaves estrangeiras das outras tabelas acompanharem o novo nome. Pular este passo não perde dados, mas o Goodb não a enxerga: o `EnsureCreated` cria uma `"app.user"` vazia ao lado de `"app_user"`, e sem ele toda instrução falha com `no such table`. O PostgreSQL não é afetado.

Acrescentar `@table("…")` com o nome que uma entidade já tinha não muda nada no PostgreSQL. A migration que o `create` escreve para isso renomeia a tabela no SQLite, de `{module}.{entity}` para esse nome.

## Ordem das colunas

Uma instrução cita toda coluna que lê ou grava; nenhuma diz `*`. A ordem é a do schema, seja qual for a ordem que a tabela do banco tenha, então uma tabela pode guardar as colunas em qualquer ordem e conter colunas que o schema não declara (veja [bancos existentes](existing-databases.md)). Uma entidade inteira (`select p`, `returning p`) é:

1. os membros de valor, na ordem de declaração;
2. depois, uma coluna para cada referência simples, na ordem de declaração (`<reference>_id`, ou o que `@column("…")` disser). Uma coleção não tem nenhuma.

Dentro de cada um dos dois, os membros das bases vêm antes dos da própria entidade, na ordem em que `extending` as lista.

<!-- example:goql
entity User {
  id: Uuid @primary;
}
-->
```goql
abstract entity Audited {
  created_at: DateTime
  creator: User
}

entity Post extending Audited {
  id: Uuid @primary
  editor: User?
  title: String
}
```

As colunas de `Post` são `created_at`, `id`, `title`, `creator_id`, `editor_id`.

A ordem das *linhas*, e dos elementos de uma coleção, é outra história: nada a fixa além de `order by`.

## Tipos de coluna

`@postgres::column_type` dá a uma coluna outro tipo PostgreSQL que não o do seu tipo GoodbQL. O tipo C# não muda; o Goodb escreve os casts no SQL. Ele vai em um membro ou em um `scalar`, e todo membro desse scalar o recebe:

```goql
scalar Address extending String @postgres::column_type("inet")

entity Account {
  id: Uuid @primary @postgres::column_type("varchar(36)")
  email: String @unique @postgres::column_type("public.citext")
  address: Address?
}
```

O texto é `name` ou `schema.name`, qualquer um deles seguido de `(n)` ou `(n, m)`. Ele é escrito no SQL sem aspas, então `varchar`, `char` e `timestamptz` mantêm o significado. Arrays não são suportados.

**O tipo dá à coluna o seu padrão; `column_type` o substitui por inteiro, incluindo o tamanho, para todo tipo GoodbQL.** A coluna precisa comportar o que o tipo promete: `String(120)` sobre `varchar(11)`, `Decimal(18, 2)` sobre `numeric(10, 2)` ou `@max_length(200)` sobre `varchar(11)` são `ORM393`. Uma coluna maior não tem problema, assim como um tipo sem tamanho sobre uma coluna com tamanho.

| Tipo GoodbQL | Tipos de coluna |
| --- | --- |
| `String` | qualquer um |
| `Uuid` | `uuid`, `text`, `varchar`, `varchar(n)` com `n` de 36 ou mais, `char(36)` |
| `Byte`, `Short` | `smallint`, `integer`, `bigint`, `numeric` |
| `Int` | `integer`, `bigint`, `numeric` |
| `Long` | `bigint`, `numeric` |
| `Decimal` | `numeric`, `numeric(p, s)` |
| `Float` | `real`, `float8` |
| `Double` | `float8` |
| `Char` | `text`, `varchar`, `varchar(n)` |
| `Bool` | `boolean` |
| `DateTime` | `timestamptz` |
| `LocalDateTime` | `timestamp` |
| `Date` | `date` |
| `Time` | `time` |
| `Json` | `jsonb` |
| `JsonText` | `json` |
| `Bytes` | `bytea` |

Os outros nomes que o PostgreSQL tem para esses (`int2`, `int4`, `int8`, `int`, `decimal`, `float4`, `bool`) são os mesmos tipos. `char(1)` não está disponível para `Char`: o PostgreSQL lê um espaço guardado nele como nenhum caractere.

**`force: true`** aceita um tipo fora desta tabela: `@postgres::column_type("text", force: true)`. Ele pula apenas essa verificação, e os casts são escritos como de costume. Você responde pelo que o banco faz então. O que foi testado:

- Um `Decimal` em `text`: ele é gravado e lido de volta, e compara e ordena como texto, de modo que `10` vem antes de `9`.
- Um `Int` em `smallint`: os valores dentro do intervalo de `smallint` funcionam; um maior é recusado pelo PostgreSQL.
- Um tipo seu sob um `Int`, como `CREATE DOMAIN quantity AS integer CHECK (VALUE >= 0)`: ele é gravado e lido, e o domain recusa o que a regra dele recusa.

Uma coluna de uma referência recebe o tipo da chave para a qual aponta, parte por parte quando a chave é composta.

**O que o banco faz então.** Uma comparação, uma ordem, `min`, `max` e um `unique` são os da coluna: `citext` ignora maiúsculas e minúsculas, `inet` ordena por endereço, e um `enum` ordena pela ordem dos seus valores. Um parâmetro sofre cast para o tipo da coluna (`$1::varchar(36)`), para que o índice seja usado; a coluna nunca sofre cast para comparar. Um parâmetro `String` sofre cast sem o comprimento (`$1::varchar`, `$1::bpchar`), porque um cast explícito para `varchar(n)` cortaria um valor mais longo sem erro. Um valor lido sofre cast de volta para o tipo do membro, e uma função de texto (`contains`, `upper`, `length`, `+`) lê a coluna como `text`. Como texto, um `inet` tem a netmask (`10.0.0.1/32`), e um `char(n)` perde os espaços no final.

**Um `Uuid` em uma coluna de texto** é gravado em minúsculas. Um que outro programa tenha gravado em maiúsculas não é encontrado.

**Os tipos precisam existir.** O Goodb não cria nenhum. [Uma extensão que o schema declara](#extensões-do-postgresql) fornece os tipos dela: as migrations a ativam antes das tabelas, e o tipo é nomeado com o schema da extensão (`@postgres::column_type("ext.citext")` com `postgres::extension citext @schema("ext")`). Um `enum` é criado antes das tabelas. Mantenha o schema de uma extensão no `search_path`: um `unique` funciona de qualquer lugar, mas uma instrução não encontra os operadores de um tipo em outro lugar, e `citext` então compara como `text`.

O SQLite não tem esses tipos: ele mantém a coluna do tipo GoodbQL, e `@sqlite::column_type` não é aceito.

**Migrations.** O `migration create` escreve `alter` para uma mudança que não pode nem recusar nem perder um valor: entre os tipos da tabela de um `Uuid` (um que `force: true` acrescenta não é um deles); para um `String`, para `text`, para `varchar` ou para um `varchar(n)` pelo menos tão longo quanto o `varchar` ou `char` que era; e para um `Decimal`, para `numeric` ou para um `numeric(p, s)` com pelo menos os mesmos dígitos antes e depois da vírgula. Remover a annotation é um `alter` somente onde a coluna do tipo GoodbQL comporta todo valor da que havia: um `Int` volta de `smallint`, e não de `bigint` nem de `numeric`. Um tamanho é alterado da mesma forma, e o tamanho de uma chave é alterado nas colunas que a referenciam. Um tamanho menor, ou um primeiro tamanho em uma coluna sem nenhum, é um dos outros casos, também sob um `column_type` que mantém a coluna como está, já que o SQLite guarda o tamanho. Um `varchar` mais longo, `text`, `numeric` e um `numeric(p, s)` com o mesmo `s` e um `p` maior não reescrevem a tabela; outro `s` reescreve. Acrescentar ou remover só o `force` não é uma mudança. Qualquer outra é escrita com `declare`, e um `alter` dela é `ORM255`. A migration executa `ALTER COLUMN … TYPE …` (com `USING` quando os valores precisam ser convertidos), e remove e adiciona de novo as chaves estrangeiras sobre a coluna, as policies que a leem e o default dela. Remover a annotation de um `Uuid` é o que move uma tabela existente de texto para `uuid`.

O que `declare` executa é o seu SQL, então um default, uma chave estrangeira e um índice no caminho são seus para tirar e recolocar. Um `declare` não pode mudar uma coluna que uma policy lê (`ORM243`): o mesmo arquivo tira a policy e a recoloca. O tenant desta tabela passa de `text` para `inet`, cujo default antigo o PostgreSQL não converteria:

<!-- example:goml
create module app;

create session tenant: String;

create entity Note {
  id: Uuid @primary;
  tenant: String @default(session.tenant);

  rules {
    postgres::policy(tenant == session.tenant);
  }
}
-->
```goml
module app

alter entity Note { remove postgres::policy(tenant == session.tenant) }

declare {
  alter entity Note { alter tenant: String @postgres::column_type("inet") @default(session.tenant) }
}
run {
  postgres::sql {
    ALTER TABLE app.note ALTER COLUMN tenant DROP DEFAULT;
    ALTER TABLE app.note ALTER COLUMN tenant TYPE inet USING tenant::inet;
    ALTER TABLE app.note ALTER COLUMN tenant
      SET DEFAULT (NULLIF(current_setting('app.tenant', true), '')::text)::inet;
  }
}

alter entity Note { add postgres::policy(tenant == session.tenant) }
```

Tirar a policy exige `--allow-destructive`. O Goodb não percebe um default que não foi recolocado.

`apply`, `status` e `baseline` comparam o tamanho de uma `external entity` com o da tabela dela (`ORM436`): uma coluna menor é recusada.

Erros: `ORM390` sem banco antes, `ORM391` `@sqlite::column_type`, `ORM392` um texto que não é um tipo, `ORM393` um tipo que não mantém os valores do membro (também uma coleção de valores de um `scalar` desses), `ORM394` um membro que diz um tipo diferente do seu `scalar`.

## Os bancos de um projeto

Um projeto com arquivos `.goql` diz em quais bancos o schema roda:

```xml
<PropertyGroup>
  <GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>   <!-- or one of the two; case is ignored -->
</PropertyGroup>
```

Sem isso, o build para com `ORM680`, que mostra a linha a colar. Outro valor é `ORM564`, e `GoodbDatabase`, o nome antigo, é `ORM681`. O build, o `goodb-language-server` e o `goodb` o leem da mesma forma. Ele nunca é deduzido dos pacotes que o projeto referencia. Um projeto sem arquivos `.goql` não precisa de nenhum.

Com um único banco, o SQL de uma unit é uma constante do método dela, e uma sessão do outro banco é recusada. Com os dois, o SQL de cada um fica em um arquivo gerado próprio.

## Um schema que roda só no PostgreSQL

Com `PostgreSql` como único valor:

- Duas entidades que são uma única tabela só no SQLite são duas tabelas, então `ORM013` não é reportado sobre elas: dois módulos com o mesmo nome em `@table("…")`, ou nomes que diferem apenas no schema. Dois módulos podem então dar o mesmo nome a um índice também.
- Um [`check`](types-and-constraints.md#check-constraints), uma policy e o `where:` de um índice podem calcular `+ - * / %` e um sinal sobre `Decimal`, e juntar textos com `+`, que o banco recebe como `||`. Aritmética sobre um `Float` e `%` de um `Double` continuam recusados (`ORM132`): C# e PostgreSQL não os calculam igual.
- O `ORM066` de `lower(…)` e `upper(…)` não é reportado, onde quer que eles estejam escritos: uma query, uma mutation, uma `view`, o corpo de uma função, uma migration.
- O código gerado não tem SQL do SQLite. Uma sessão SQLite recusa cada unit e o `GetAsync` de um schema desses, e `GoodbSqlite.EnsureCreatedAsync` recusa o schema inteiro antes de qualquer instrução, cada um citando `GoodbDatabases`.
- `goodb migration apply`, `status`, `baseline`, `mark` e `script` recusam o SQLite, quando o projeto assim diz ou quando as migrations declaram o que só o PostgreSQL comporta. O `create` não exige nada do SQLite.
- Um projeto que este referencia mantém a própria configuração. Uma aplicação dos dois tipos abre uma sessão SQLite e executa as units das bibliotecas que valem ali; as deste projeto lançam, e `EnsureCreatedAsync` recusa como acima. Uma aplicação cujas migrations contêm as tabelas de uma biblioteca exclusiva do PostgreSQL também declara a propriedade.

As migrations escritas antes da propriedade são reproduzidas com o mesmo texto e o mesmo `migrations.lock`. Acrescentar `Sqlite` traz os erros de volta, no schema e nas migrations.

## Um schema que roda só no SQLite

Com `Sqlite` como único valor, uma coluna pode ter o nome de uma coluna de sistema do PostgreSQL (`ORM116` não é reportado), e duas tabelas que só o PostgreSQL tomaria por uma são duas. Os nomes que `ORM032` compara são os do SQLite: um conjunto para tabelas e índices, comparados inteiros, e as constraints de cada tabela. Assim, duas tabelas podem ter cada uma um `unique` com o mesmo nome, e um índice pode ter o nome de uma constraint. O código gerado não tem SQL do PostgreSQL, cujas sessões são recusadas, assim como os comandos `goodb migration` sobre PostgreSQL.

Os limites do PostgreSQL também não são reportados:

- Os 63 bytes que ele mantém de um nome: duas colunas de uma entidade podem diferir depois deles (`ORM013`), e os nomes de uma função de banco (`ORM370`), de uma chave estrangeira (`ORM625`), de uma extensão (`ORM386`) e de uma role (`ORM520`) podem ser mais longos.
- O que ele exige dos nomes de policies (`ORM359`, `ORM522`). O SQLite não tem nenhuma.
- Um membro `JsonText` pode estar em um índice (`ORM508`).
- Um módulo ou uma tabela pode estar no schema de banco `goodb`. O histórico de migrations é a tabela `goodb_migration_history` no SQLite.

Acrescentar `PostgreSql` depois traz esses erros de volta, no schema e nas migrations. O comando `goodb` lê os bancos do projeto na pasta atual. Sem um, ele trata um comando para um banco SQLite como de um projeto só de SQLite, e todo outro comando reporta os limites.

Estas são regras da linguagem, e valem para todo projeto:

- Duas constraints de uma tabela diferem nos primeiros 63 bytes dos nomes (`ORM032`): uma migration encontra uma constraint por eles em qualquer dos bancos. Um nome gerado é cortado ali com um hash, para que seja o mesmo em toda parte.
- Uma chave tem no máximo 32 colunas (`ORM165`).
- O que é escrito para o PostgreSQL precisa ser bem formado: `to:` nomeia uma role, e nunca `"public"` nem `"none"` (`ORM520`), e uma entidade com uma policy para uma role também tem uma para toda role (`ORM521`).

## Entidades externas

`external entity` mapeia uma tabela que este projeto não possui: a de outro projeto sobre o mesmo banco, cujo dono a declara `entity`, ou a de ninguém daqui.

```goql
module platform

@table("operators")
external entity Operator {
  id: Uuid @primary
  name: String
}
```

- Ela é consultada e gravada como qualquer entidade, e uma referência a ela cria uma chave estrangeira.
- Ela nunca é criada, alterada nem removida: nem pelo `EnsureCreated`, nem por uma migration.
- Declare apenas os membros de que precisa. Um `insert` que omite uma coluna obrigatória da tabela é recusado pelo banco, não pelo build.
- `external` fica antes de `entity`, depois das annotations. Não combina com `abstract entity` nem `trait` (`ORM430`), e nada estende uma entidade externa (`ORM431`).
- Ela não aceita `postgres::policy`, própria ou herdada (`ORM433`): row level security da tabela é do dono dela.
- Ela não aceita índice, nem `@index` ou `@postgres::index` depois de um membro, nem `index` ou `postgres::index` em `rules`, próprios ou herdados (`ORM551`): o Goodb não cria nada na tabela dela. Ela aceita um `unique(…, where: …)` parcial em `rules`, que diz que a tabela tem esse índice unique: `matched by` pode nomeá-lo, e o `apply` não o procura.
- Um projeto não pode declarar uma entidade de um mesmo nome das duas formas (`ORM432`).
- Ela mapeia uma tabela. Para uma view do banco, escreva `external view`: `apply`, `status` e `baseline` recusam uma
  `external entity` que seja uma (`ORM436`).
- Veja [migrations](migrations.md#entidades-externas) para o que o `apply` procura no banco.

### Views externas

`external view` mapeia uma view que este projeto não cria. Ela declara as colunas que são lidas, e é lida como qualquer
outra [view](queries.md#views):

```goql
module sales

entity Shop {
  id: Uuid @primary
  name: String
}

@table("shop_revenue")
external view ShopRevenue {
  shop: Shop
  total: Decimal @column("sum")
}

query shop_revenue_by_shop(shop: Uuid) {
  from r in ShopRevenue where r.shop.id == shop select r
}
```

- O `EnsureCreated` e as migrations nunca a criam, alteram ou removem. `apply`, `status` e `baseline`
  [procuram por ela](migrations.md#views-externas). Uma view materializada do PostgreSQL também é uma, e quem a cria é
  quem faz o refresh dela (`ORM697`).
- Nunca se grava nela, e nada a referencia (`ORM689`).
- Os membros dela aceitam `@column` e `@postgres::column_type`. Ela não tem chave, então não tem `GetAsync`, nem `rules`,
  nem coleção de entidades, e não estende nada (`ORM688`).
- **O Goodb não sabe o que ela lê.** Uma unit sobre ela não é comparada com os valores da sessão, e nenhuma role é
  recusada por causa de uma policy de uma tabela por baixo dela. No PostgreSQL, as policies valem para quem lê só quando
  a view que lê a tabela tem `security_invoker` e nenhuma no caminho é materializada; o `goodb migration status` avisa
  das outras.

## Funções do banco de dados

Um schema declara uma função que o banco tem, no nível de um módulo, e todo arquivo do módulo pode [chamá-la](advanced-units.md#funções-do-banco-de-dados):

```goql
module app

function unaccent(value: String): String = "public.unaccent"
function similarity(left: String, right: String?): Double? = postgres::"public.similarity", sqlite::"similarity"
```

O texto é o nome no banco, `name` ou `schema.name`, com as maiúsculas e minúsculas dele. Cada parte é escrita **entre aspas, como um identificador**: nada dele é SQL.

- Um parâmetro é um tipo de valor, com `?` quando aceita null, ou um `Set`, `List`, `Bag` ou `Map` de valores. O resultado é um tipo de valor, com `?` quando pode ser null. Nenhum dos dois é um `scalar` (`ORM370`): escreva o tipo que ele estende, que aceita os valores do scalar como eles são. **O build acredita na declaração**: ele não pode perguntar ao banco. Um resultado declarado sem `?` que seja null falha quando a linha é lida.
- Sem um tipo, como em `function lock_key(key: Long) = "lock_key"`, a função não devolve nada, e uma mutation [a chama como um comando](mutations.md#chamando-uma-função-que-não-devolve-nada).
- No PostgreSQL, um argumento que não é um parâmetro sofre cast para o tipo declarado. Declare o tipo que a coluna tem: sobre um que difere, como `citext` declarado como `String`, o valor é convertido antes da chamada.
- Um nome sem banco serve para os dois. O SQLite não tem schemas, então `"schema.name"` é um nome só para o PostgreSQL.
- `postgres::"…", sqlite::"…"` dá um nome para cada banco citado. Uma unit que chama uma função sem nome para o banco da sua sessão lança `NotSupportedException` antes de qualquer instrução rodar.
- Uma função não pode ter o nome de outra função, `alias` ou unit do seu módulo (`ORM371`), e nenhuma linha, `let`, lambda ou parâmetro das units do módulo pode ter o nome dela.

Alguns nomes que parecem funções são só sintaxe do PostgreSQL, e um nome entre aspas nunca é um deles. Uma declaração que dá um deles ao PostgreSQL, sem schema ou em `pg_catalog`, é `ORM370`, que diz o que escrever:

| Nome | Em GoodbQL |
| --- | --- |
| `coalesce` | `a ?? b` |
| `greatest`, `least` | `a > b ? a : b`, `a < b ? a : b`. Diferem quando um deles falta: o PostgreSQL dá o outro. |
| `nullif` | `a == b ? null : a` |
| `trim` | A função `postgres::"btrim"`, que tira espaços, ou `trim(a)`, que tira todo espaço em branco |
| `cast` | `a as Type` |
| `current_timestamp`, `localtimestamp`, `current_date` | `now()`, `now() in zone tz`, `(now() in zone tz).date` |
| `current_role`, `user`, `current_catalog` | as funções `postgres::"current_user"` e `postgres::"current_database"` |
| `current_time`, `localtime`, `grouping`, `merge_action`, `treat`, e as formas `xml…` e `json_…` | nada |

`extract`, `json_object`, `normalize`, `overlay`, `position`, `substring` e `xmlexists` também são funções, chamadas com vírgulas e sem palavras: `position` é `"position"(texto, parte)`. Uma função sua pode ter qualquer nome, com o seu schema: `postgres::"public.coalesce"`. O SQLite tem funções com alguns desses nomes, então `sqlite::"coalesce"` é aceito, e também `"coalesce"` em um projeto só de SQLite. Para uma que o SQLite não tem, como `sqlite::"greatest"`, o seu programa [registra a função](#no-sqlite). Uma migration escrita antes continua a ser lida com um nome desses.

Uma função com um corpo entre chaves não é uma função do banco: ela é [escrita em GoodbQL](advanced-units.md#funções-com-corpo), e o banco nunca a tem.

### Uma função pura

O Goodb toma toda função do banco por uma que pode dar outro valor a cada chamada, como `gen_random_uuid` faz. A maioria não é
assim, e `@pure` diz isso:

```goql
module app

@pure
function tax(amount: Int): Int = "tax"
```

**Em um comando, duas chamadas com os mesmos argumentos dão o mesmo resultado, e uma chamada não altera nada.** Uma função que
lê uma tabela ou uma configuração pode ser `@pure`. Uma que escreve, pega um lock, ou lê uma sequência, um número aleatório ou o
relógio que corre não é. O build acredita na annotation, como acredita nos tipos.

O Goodb então escreve a chamada onde o valor dela é lido, e o banco consegue fazer busca por um índice: uma
[query com nome](shapes-joins-and-subqueries.md#antes-de-from) que é lida duas vezes, um `let` de uma view e um
[argumento](advanced-units.md#funções-com-corpo) que um corpo lê duas vezes deixam de ser calculados à parte, e o `returning` de um
`insert … else keep` simples aceita a chamada. Um `let` de uma query continua a ser uma só chamada.

- Ela fica antes de `function`, para todos os nomes da declaração. Em qualquer outro lugar é `ORM036`. Uma função com corpo é tão
  pura quanto o que ela chama, e uma função da linguagem não precisa de nenhuma.
- No PostgreSQL a função precisa ser `STABLE` ou `IMMUTABLE`. **Um `CREATE FUNCTION` que não diz nada é `VOLATILE`**: o banco
  então não faz busca por índice em um join, e o que uma função assim lê de uma tabela pode mudar entre duas chamadas.
  `goodb migration status` e `apply --project` avisam disso, com o `ALTER FUNCTION … STABLE` a executar.
- No SQLite, registre-a com `isDeterministic: true`, e qualquer outra função sem ele. Sem ele os resultados são os mesmos, com mais
  chamadas.
- Ela não promete um índice sobre a função, que precisa de `IMMUTABLE`, e um `check` e uma policy continuam a não chamar nenhuma
  (`ORM374`).

### Tipos de coluna de uma função

No PostgreSQL, um argumento que não é um parâmetro sofre cast para o tipo declarado, então uma coluna `daterange` de um membro `String` chegaria a `upper_inf` como `text`, que não tem essa função. Um parâmetro e o resultado aceitam [`@postgres::column_type`](#tipos-de-coluna), depois do tipo e do `?` dele:

```goql
function is_open(period: String @postgres::column_type("daterange")): Bool = postgres::"pg_catalog.upper_inf"
function hull(one: String @postgres::column_type("daterange"), other: String @postgres::column_type("daterange")):
  String @postgres::column_type("daterange") = postgres::"pg_catalog.range_merge"
```

- As regras são as de um membro: apenas um `String` ou um `Uuid`, e `ORM390` a `ORM393`. Qualquer outra annotation é `ORM036`, e uma coleção não aceita tipo de coluna.
- Uma coluna exatamente desse tipo é passada como está. Todo o resto sofre cast para o tipo: uma coluna de outro tipo, uma coluna `String`, um parâmetro C#, um valor de sessão, um literal e o que é calculado. Um tipo texto recebe o cast sem o comprimento, então nada é cortado.
- Um resultado com tipo de coluna é um valor desse tipo, como uma coluna dele: é lido como o tipo GoodbQL, um valor comparado com ele sofre cast para o tipo, e ele vai para outra função do mesmo tipo como está.
- No SQLite, a annotation não muda nada. O [`migration status`](migrations.md#funções-que-estão-faltando) procura a função com esses tipos; ele não pergunta o que ela retorna.

### Criando a função

O Goodb não cria a função nem a compara. Uma função de uma extensão vem com a [extensão](#extensões-do-postgresql), que o schema declara:

```goql
module app

postgres::extension unaccent @schema("public")

function unaccent(value: String): String = "public.unaccent"
```

Uma que nenhuma extensão traz é criada por uma migration, em um bloco `sql` do arquivo do [`migration create`](migrations.md) ou de um escrito à mão:

```goml
postgres::sql {
  CREATE FUNCTION public.initials(value text) RETURNS text LANGUAGE sql IMMUTABLE AS $$ SELECT left(value, 1) $$;
}
```

Uma função que não existe é um erro do banco, e a exceção do provider chega ao chamador como é. O [`migration status`](migrations.md#funções-que-estão-faltando) diz quais funções declaradas o banco não tem.

## Extensões do PostgreSQL

Um schema declara as extensões de que o banco precisa, no nível de um módulo:

```goql
module app

postgres::extension unaccent @schema("public")
postgres::extension "uuid-ossp"
```

- O nome vai entre aspas quando não é um identificador. Sem `@schema`, o schema é `public`. O nome e o schema são identificadores, sempre escritos entre aspas no SQL: nada deles é SQL.
- Uma extensão pertence ao banco, não ao módulo. Declarada duas vezes com o mesmo schema, é uma só; com dois schemas, o build falha e cita os dois lugares (`ORM387`).
- O banco é escrito: sem `postgres::`, ou com `sqlite::`, o build falha (`ORM385`). O SQLite ignora extensões.
- `extension` não é uma palavra reservada: um membro pode ter esse nome.
- Nenhuma versão é declarada, e nada é criado com `CASCADE`: declare o que uma extensão exige, antes dela.
- Tipos de extensões não podem ser colunas.

As [migrations](migrations.md#extensões) as ativam, assim como `GoodbPostgres.EnsureCreatedAsync`, que lança `InvalidOperationException` onde o `apply` recusa.

### No SQLite

O SQLite não tem funções armazenadas: o programa registra cada uma em toda conexão que o Goodb abre.

```csharp
var sessions = GoodbSqlite.CreateSessionFactory(
    connectionString,
    new SqliteOptions
    {
        ConfigureConnection = connection =>
            connection.CreateFunction("unaccent", (string value) => Unaccent(value), isDeterministic: true),
    }
);
```

O nome é o declarado para o SQLite, sem aspas. A função recebe e retorna valores como o SQLite os armazena: números inteiros e `Bool` como inteiros (0 ou 1), `Float` e `Double` como números reais, e `Decimal`, `Uuid`, datas, horas e JSON como textos. Um parâmetro de coleção chega como o texto de um array JSON, ou de um objeto JSON para um `Map`. Dê ao parâmetro C# um tipo nullable onde a declaração tem `?`.
