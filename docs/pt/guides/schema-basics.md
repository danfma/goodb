# Fundamentos do schema

Como os arquivos `.goql` são estruturados: módulos, entidades, membros, tipos de valor nativos, chaves primárias, tokens de concorrência e valores padrão preenchidos pelo schema.

## Módulo

```goql
module app
```

Um módulo corresponde a um schema do banco de dados e entra no namespace gerado. Com um root namespace e uma pasta de schema, o código gerado usa um caminho de namespace em PascalCase.

### Nomes iguais em vários módulos

Dois módulos podem declarar entidades com o mesmo nome. Um nome, então, se refere à entidade do módulo que o usa:

- Uma query, uma mutation e cada um dos seus bindings `with` leem a entidade do `module` do próprio arquivo.
- Um arquivo declara o módulo antes de tudo (`ORM095`).
- Uma referência, o `extending`, o tipo de um parâmetro e a entidade de uma unit seguem a mesma regra, descrita abaixo.

### Nomes entre arquivos e módulos

Nenhum arquivo é citado pelo nome. Um nome de entidade, trait, entidade abstrata, scalar ou alias é procurado:

1. no módulo do arquivo, em todos os arquivos dele;
2. se não estiver lá, no projeto inteiro, onde só uma declaração pode ter esse nome.

Quando mais de uma declaração fora do módulo tem o nome, o build falha (`ORM043`): escreva `module.Name`, que significa essa declaração e nenhuma outra. `module.Name` é aceito em qualquer lugar onde um nome desses aparece: o tipo de um membro, o elemento de uma coleção, `extending`, `alias Name = module.Type`, o tipo de um parâmetro, `from x in module.Entity`, `join`, `insert`, `update` e `delete`.

<!-- example:goql schema/season.goql
module kitchen;

entity Season {
  id: Uuid @primary;
}
-->
<!-- example:goql schema/platform.goql
module platform;

external entity Operator {
  id: Uuid @primary;
}
-->
```goql
module kitchen

entity Menu {
  id: Uuid @primary
  season: Season                 # an entity of another file, found by its name
  operator: platform.Operator    # the module is written only where it says more
}
```

Em `from x in c.orders`, `c` é o alias de uma linha antes de ser um módulo. Uma unit com um alias igual ao nome de um módulo que ela também escreve como módulo é `ORM434`: renomeie o alias. Uma função não é procurada no projeto todo: a de outro módulo é sempre escrita como `module.name(…)`.

No PostgreSQL, referências entre módulos criam chaves estrangeiras entre os schemas deles; no SQLite, as tabelas são `"module.table"`. Os módulos podem se referir uns aos outros.

## Entidade

Um módulo declara uma entidade uma única vez, somando todos os seus arquivos (`ORM013`); a `abstract entity` é a exceção, já que todo arquivo que a estende a declara, como acontece com um `trait`.

Uma `abstract entity` não tem tabela, por isso nenhuma referência ou coleção aponta para ela (`ORM096`).

<!-- example:goql
entity Post {
  id: Uuid @primary;
  author: User;
}
-->
```goql
entity User {
  id: Uuid @primary
  email: String @unique
  created_at: DateTime
  bio: String?
  posts: Set<Post>
  version: Int @concurrency
}
```

Nomes de entidade são em PascalCase. Nomes de membro são em snake_case no GoodbQL e viram membros em PascalCase no C# gerado.

## Sintaxe de membro

Um membro é um nome, um tipo e, opcionalmente, annotations:

```goql
entity Account {
  id: Uuid @primary
  email: String @unique @max_length(200)
  nickname: String?
}
```

Um membro é obrigatório, a menos que o tipo venha seguido de `?`. Um valor obrigatório é `required` no C#; um opcional é nullable.

### Quebras de linha, ponto e vírgula e vírgulas

Uma **quebra de linha** encerra cada item nos arquivos `.goql` e `.goml`: declarações de nível superior, membros de entidade e de record, regras dentro de `rules { … }`, cláusulas `let`, atribuições em `insert`/`set`/`else update`, campos em `select`/`returning`/shapes e instruções de migration.

- Escreva `;` apenas entre dois itens na mesma linha (`entity E { id: Int @primary; name: String }`). Dois itens em uma linha sem `;` são recusados (`ORM655`). As cláusulas de uma query não precisam de `;` entre si (`from e in Item let n = e.id where n > 0 select e`), a não ser dois `let` na mesma linha. Um `;` no fim da linha continua sendo aceito, para que migrations já aplicadas mantenham o hash, mas código novo o omite.
- Escreva `,` apenas em listas — dentro de `( … )`, `[ … ]`, `order by a, b`, `matched by a, b` ou `extending A, B`. Uma vírgula entre itens dentro de `{ … }` é recusada (`ORM656`).
- Dentro de `( … )` e `[ … ]`, uma quebra de linha não encerra o item. Fora deles, um item continua na linha seguinte quando a linha termina com um operador (`=`, `+`, `&&`, `??`, `?`, `:`, `.`, `?.`, …) ou quando a linha seguinte começa com um operador binário, `.`/`?.`, `?`, `:`, `by (` ou (para membros de entidade) `@`.
- Em declarações de nível superior sem corpo (`module`, `scalar`, `session`, `function`, `postgres::extension`), as annotations vão na mesma linha; um `@` na linha seguinte pertence à declaração de baixo (`@table("…")` antes de `entity`).

## Tipos de valor

| GoodbQL | C# |
| --- | --- |
| `String` | `string` |
| `Char` | `char` |
| `Byte`, `Short`, `Int`, `Long` | `byte`, `short`, `int`, `long` |
| `Bytes` | `byte[]` |
| `Float`, `Double` | `float`, `double` |
| `Decimal` | `decimal` |
| `Bool` | `bool` |
| `Uuid` | `Guid` |
| `DateTime`, `LocalDateTime` | `DateTime` |
| `Date` | `DateOnly` |
| `Time` | `TimeOnly` |
| `Json`, `JsonText` | `string` |

Os nomes diferenciam maiúsculas de minúsculas: `string`, `uuid` ou `int` são tipos desconhecidos (`ORM003`).

## Tamanhos de tipos

`String(n)` e `Decimal(p, s)` dizem o tamanho da coluna. `@max_length`, `@length` e `@min` são regras sobre os valores (um `CHECK`), e não o tamanho.

```goql
scalar Code extending String(8)

entity Product {
  id: Uuid @primary
  name: String(120)
  price: Decimal(18, 2) @min(0)
  secret: String(200) @min_length(12)
  code: Code
}
```

| GoodbQL | PostgreSQL | SQLite |
| --- | --- | --- |
| `String` | `text` | `TEXT` |
| `String(n)`, `n` de 1 a 10485760 | `varchar(n)` | `TEXT` e um `CHECK` sobre o comprimento |
| `Decimal` | `numeric` | como antes |
| `Decimal(p, s)`, `p` de 1 a 28, `s` de 0 a `p` | `numeric(p, s)` | um `CHECK` sobre o maior valor |

Um tamanho pode ser usado em um membro, de uma entidade ou de um `record`, na base de um `scalar` e em um `alias`. O tipo em C# não muda, e dois tamanhos do mesmo tipo são comparados e atribuídos como antes. Nada mais aceita tamanho (`ORM569`), `Decimal(p)` e um número fora do intervalo são `ORM568`, e uma regra que o tamanho torna inútil ou impossível (`String(8) @max_length(8)`, `String(8) @min_length(9)`, um `@default` que não cabe) é `ORM570`. Uma referência composta que compartilha uma coluna com o dono precisa do mesmo tamanho nos dois (`ORM394`).

**O que o banco de dados recusa.** Um texto mais longo que `n` e um número com mais dígitos antes da vírgula do que a coluna comporta. O PostgreSQL descarta, sem erro, os espaços que um `varchar(n)` tenha além do fim.

**Decimais que seriam arredondados.** O PostgreSQL arredonda em silêncio o que é gravado em `numeric(p, s)`. Um valor do C# que possa chegar a uma coluna dessas e tenha mais casas decimais do que ela comporta (zeros no final não contam) é recusado no C# (`ArgumentException`), com o membro e o tamanho, e não o valor. O mesmo vale, em um `insert` ou um `update`, para:

- um parâmetro, sozinho, em um ramo de `? :` ou em qualquer lado de `??` e `??=`;
- um membro de um `record`, seja ele um parâmetro, um item de uma lista ou um item de uma coleção;
- um valor de sessão (`session.x`), atribuído ou obtido por `@default(session.x)`;
- o valor de um binding `with`.

Não importa qual ramo ou lado o banco de dados escolheria: um parâmetro pode ser recusado mesmo que não fosse usado. O que o chamador e a sessão fornecem é conferido antes de qualquer envio. O valor de um binding `with` só é conhecido depois que a instrução dele roda, e é conferido antes da instrução que o envia: nesse caso a transação da sessão não deve receber commit, e sem transação o que já rodou permanece. Um valor escrito em uma unit é apontado no build (`p.price = 1.239` é `ORM570`). O que o SQL calcula (`set { p.price = p.price * p.rate }`) é arredondado pelo PostgreSQL. Um filtro nunca é arredondado: `price == 1.239` sobre `numeric(18, 2)` não encontra nenhuma linha.

## Comentários

Tanto `#` quanto `//` começam um comentário que vai até o fim da linha, e `/*` começa um que vai até o próximo `*/`, como no C#: ele pode ocupar várias linhas e não aninha. Um comentário pode aparecer em qualquer lugar onde caiba um espaço, em schemas, queries e mutations. Dentro de um texto, essas marcas fazem parte do texto, então `@default("https://example.com/#top")` mantém as duas. Um `/*` sem fechamento é um erro. Não há outro tipo de comentário: `--` são dois sinais de menos.

```goql
# A comment on a line of its own.
entity Link {            // after a brace
  id: Uuid @primary     # after a member
  url: String
  /* A comment
     over two lines. */
}
```

## Quebras de linha em um texto

Um texto entre aspas pode ocupar várias linhas e mantém as quebras de linha do arquivo. Um checkout do Git que troca `CRLF` por `LF`, ou o contrário, muda o texto de um check, de uma policy ou de um valor sem que ninguém o tenha escrito. Um texto com um `CRLF` escrito no arquivo gera um warning, `ORM530`, uma vez por texto, em schemas, queries, mutations e migrations. Quebras de linha fora de um texto e o escape `\r` de uma query ou mutation não geram nenhum, assim como o corpo de um bloco `sql` de uma migration, que o Goodb não lê. Mantenha os arquivos com `LF`:

```
*.goql text eol=lf
*.goml text eol=lf
```

O `migration create` trata `CRLF` e `LF` como o mesmo texto, assim como o hash de `migrations.lock`, e grava `LF`.

## Chaves primárias e concorrência

<!-- example:name account -->
```goql
entity Account {
  id: Uuid @primary
  balance: Decimal
  version: Int @concurrency
}
```

O membro primário é a identidade da entidade. Uma entidade tem uma chave primária. Uma chave de um único membro é escrita nesse membro, e `primary(code)` no bloco `rules`, para um membro que a própria entidade declara, é recusado (`ORM623`). Uma chave de vários membros é declarada nesse bloco, `primary(order, line)`; veja [chaves compostas](references-and-collections.md#referências-a-uma-chave-composta). Uma segunda chave primária é um erro de build (`ORM036`).

Um membro `@concurrency` é um número que não é opcional nem faz parte da chave (`ORM030`, `ORM157`). O Goodb grava 0 no insert e soma 1 em cada `update` da entidade, na mesma instrução, por isso nenhum comando o atribui (`ORM158`). O Goodb não acrescenta uma condição: a mutation diz qual versão espera, e um resultado de zero linhas, ou `null` com `returning`, significa que outra pessoa alterou a linha antes.

<!-- example:uses account -->
```goql
mutation set_balance(id: Uuid, version: Int, balance: Decimal) {
  update Account a
  where a.id == id && a.version == version
  set { a.balance = balance }
  returning one a.version
}
```

Uma versão `Byte` para em 255, onde o update é um erro do banco de dados. Um `Short` para em 32767 da mesma forma no PostgreSQL; o SQLite armazena o número, e a leitura falha. Um `Float` deixa de contar depois de 2^24, e um `Double`, depois de 2^53. Use `Int` ou `Long`.

## Valores que o banco de dados ou o schema preenchem

```goql
entity Order {
  id: Long @primary @generated
  created_at: DateTime @default(now())
  status: String @default("open")
  total: Decimal
}
```

`@generated` vai em um membro `Short`, `Int` ou `Long` que seja sozinho a chave primária. A coluna é `GENERATED ALWAYS AS IDENTITY` no PostgreSQL e `INTEGER PRIMARY KEY AUTOINCREMENT` no SQLite. Sobre uma tabela que já existe, uma coluna `serial` e os dois tipos de identity funcionam, inclusive com `overwrite`. Uma migration cria uma coluna dessas junto com uma tabela nova; para um membro que ganha ou perde `@generated` em uma tabela existente, o `create` escreve um `declare` com um `todo`, e você escreve o SQL. Uma chave `Uuid` e um valor vindo de um trigger não são suportados. Uma coluna que o banco calcula é um [membro calculado com `@stored`](types-and-constraints.md#um-membro-calculado-que-a-tabela-guarda).

`@default(value)` recebe um literal do tipo do membro, verificado como os valores de `@min` e `@one_of`, `now()` para um `DateTime`, ou uma [função do banco de dados](#um-default-dado-por-uma-função). O membro do [`index`](references-and-collections.md#list-com-um-index) de uma `List` também é preenchido, com a próxima posição. Um insert que omite o membro omite a coluna, e o `DEFAULT` da tabela a preenche. O DDL e as migrations o colocam na coluna, de modo que um membro obrigatório com default pode ser adicionado a uma tabela que já tem linhas. Uma tabela que o Goodb não criou [precisa tê-lo](existing-databases.md#defaults-que-a-tabela-precisa-ter). Em um default JSON, cada aspa é escrita como `\"`: `@default("{\"a\": \"b\"}")`.

Uma chave não tem default, com duas exceções. Um membro de uma chave de **vários** membros pode receber um [valor de sessão](multi-tenancy.md#o-tenant-na-chave), `@default(session.tenant_id)`, e o único membro de uma chave pode receber uma [função](#um-default-dado-por-uma-função), já que cada linha ganha outro valor. Um literal ou `now()` em uma chave, um valor de sessão em uma chave de um membro só e uma função em uma parte de uma chave de vários são `ORM156`. Uma referência não aceita `@default`.

### Um default dado por uma função

```goql
module app

function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7"
function next_code(prefix: String): String = "public.next_code"

entity Product {
  id: Uuid @primary @default(uuidv7())
  code: String @default(next_code("P"))
}
```

`@default` chama uma [função](custom-types-and-database-features.md#funções-do-banco-de-dados) declarada pelo módulo onde ele está escrito, ou uma de outro módulo, escrita com o nome dele: `@default(platform.uuidv7())`. O Goodb não tem função própria aqui: quem lê o schema vê que o banco de dados a tem.

Um trait ou uma `abstract entity` leva seus defaults para tudo o que o estende, e cada um continua chamando a função do módulo que o declara. O módulo que estende não declara nada, e uma função de mesmo nome nele não muda nada:

```goql
module platform

function new_id(): Uuid = postgres::"pg_catalog.uuidv7"

trait Identified { id: Uuid @primary @default(new_id()) }
```

Em outro módulo, `entity Menu extending platform.Identified { name: String }` é tudo o que se precisa escrever: o `id` de um `Menu` é preenchido por `platform.new_id()`.

`platform::new_id()` é `ORM156`: um módulo usa `.`.

- Os argumentos são apenas literais: um texto, um número, `true` ou `false`. Um membro da linha, um valor de sessão ou outra chamada é `ORM525`.
- O resultado tem o tipo do membro, e um declarado com `?` exige um membro opcional (`ORM156`).
- Um `insert` que omite o membro deixa a coluna para a tabela, que chama a função uma vez por linha. O `returning` dá o valor gravado, e um binding `with` o guarda. Atribua o membro para gravar o seu próprio valor: não é preciso `overwrite`, já que o membro não é `@generated`.
- A coluna tem a chamada como `DEFAULT`, então uma linha inserida por outro programa também recebe um valor. No SQLite, uma chave de um único número inteiro é o número da linha, e o `DEFAULT` dela nunca é lido: ali o `insert` do Goodb grava a chamada.
- Um `matched by` sobre uma chave que é um membro desses, que o insert não atribui, não consegue encontrar nenhuma linha (`ORM526`). Sobre um membro `@unique` ele é aceito: uma função como o usuário da sessão dá o mesmo valor a várias linhas.
- Uma [parte compartilhada](references-and-collections.md#referências-que-compartilham-membros-do-dono) de uma chave preenchida por uma função é comparada chamando a função de novo, por isso uma função que dá um valor diferente a cada vez não pode preenchê-la: atribua o valor.

No SQLite, a função é uma que a aplicação registra em cada conexão (`ConfigureConnection` de `SqliteOptions`), ou uma do próprio SQLite. A coluna tem o default, portanto:

- um programa que insere sem a função registrada falha com `no such function` (leituras e updates continuam funcionando), e o `goodb migration apply` também, quando precisa dar um valor a linhas que já existem;
- `PRAGMA trusted_schema=off` recusa uma função da aplicação em um default;
- registre uma função que dá um valor novo sem `isDeterministic`, ou o SQLite a chama uma única vez para muitas linhas;
- um `Uuid` é um texto em maiúsculas no SQLite: uma função que gera um retorna `id.ToString("D").ToUpperInvariant()`.

Uma função sem nome para o SQLite fica de fora da coluna no SQLite, e uma unit que a chamaria lança `NotSupportedException`, como faz uma [chamada](custom-types-and-database-features.md#funções-do-banco-de-dados).

#### Um UUID de versão 7

Chaves de versão 7 são ordenadas pelo tempo, o que mantém o índice compacto. Há duas formas de obter uma:

- **pelo banco de dados**, com `function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7"` e `@default(uuidv7())` (PostgreSQL 18; em um mais antigo, `gen_random_uuid()` dá a versão 4);
- **pela aplicação**, sem default, passando `Guid.CreateVersion7()` para a mutation. Funciona em qualquer banco de dados.

```csharp
await session.AddProduct(Guid.CreateVersion7(), "chair");
```

Quem pode atribuir o quê, `overwrite` e upsert estão em [queries e mutations](mutations.md#valores-que-o-schema-preenche). A entidade continua como era: um membro `@generated` é `required` no C#, porque uma entidade é o que uma query retorna.

Uma constraint unique sobre vários membros é escrita na entidade. Ela pode citar uma única referência, que vale pela chave estrangeira dela:

<!-- example:goql
entity Warehouse {
  id: Int @primary;
}
-->
```goql
entity Shelf {
  id: Int @primary
  warehouse: Warehouse
  code: String

  rules {
    unique(warehouse, code)
  }
}
```

A chave primária e cada constraint unique são as chaves que um [upsert](mutations.md#upsert-matched-by--else) pode citar em `matched by`.

## Valores de sessão e policies

`session tenant_id: Uuid` declara um valor que uma sessão guarda, e `policy(tenant_id == session.tenant_id)` no bloco `rules` de uma entidade ou de um trait restringe cada sessão às próprias linhas (`postgres::policy` somente no PostgreSQL, sem isolamento no SQLite; um projeto só com SQLite não faz build com `policy`, `ORM696`). Veja [multi-tenancy](multi-tenancy.md), com o que uma policy não protege.

## Exemplo atual

```goql
module app

entity User {
  id: Uuid @primary
  email: String
  created_at: DateTime
  bio: String?
  posts: Set<Post>
  version: Int @concurrency
}

entity Post {
  id: Uuid @primary
  title: String
  author: User
}
```

Juntas, essas entidades mostram um módulo completo, com referências, coleções, valores opcionais e um token de concorrência.
