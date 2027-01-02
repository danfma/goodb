# Tipos, constraints e índices

Annotations, check constraints, índices, os tipos de data e hora, decimal, JSON e binários, além das declarações
reutilizáveis `alias`, `scalar`, `trait` e `abstract entity`.

## Annotations

Uma annotation é `@name` ou `@name(arguments)`. Ela tem um lugar só:

- O que declara **uma coisa só** recebe as annotations **depois** do tipo ou do nome, e termina na quebra de linha (ou
  em `;` antes de outro item na mesma linha): `module sales @schema("vendas")`,
  `scalar Money extending Decimal @min(0)`, `name: String @max_length(120)`. Fora de uma entidade, as annotations de uma
  declaração de uma linha ficam na linha dela; um `@` na linha seguinte pertence à declaração de baixo.
- `@table(…)` fica **antes** de uma `entity` ou `external entity`; as regras no nível da entidade ficam em
  `rules { … }`, no fim do corpo.

Um membro com várias pode continuar nas linhas de baixo, recuadas sob ele:

<!-- example:name customer -->
```goql
entity Customer {
  id: Long @primary
  code: String @unique
    @column("customer_code")
    @regex("^[A-Z]{3}[0-9]+$")
}
```

<!-- example:uses customer -->
```goql
scalar Money extending Decimal @min(0)

@table("tb_invoices")
entity Invoice {
  id: Long @primary
  number: Int
  issued_at: Date
  due_at: Date
  customer: Customer @column("customer_ref")
  total: Money

  rules {
    unique(customer, number)
    check(issued_at <= due_at, name: "invoice_dates")
  }
}

entity InvoiceLine { invoice: Invoice; position: Int; description: String; rules { primary(invoice, position) } }
```

| Annotation | Onde | O que diz |
| --- | --- | --- |
| `@primary`, `primary(…)` | um membro ou scalar; `rules`, com membros | Chave primária |
| `@concurrency` | um membro ou scalar | Token de concorrência otimista, contado pelo Goodb |
| `@generated` | um membro | O banco preenche a chave |
| `@default(value)` | um membro | O que um insert grava quando o membro é omitido |
| `@unique`, `unique(…)` | um membro ou scalar; `rules`, com membros | Não há duas linhas iguais; com `where:`, um [índice unique parcial](#índices-unique-parciais) |
| `@index`, `index(…)` | um membro; `rules`, com membros | Um [índice](#índices) |
| `@check(expression)`, `check(expression)` | um membro ou scalar; `rules` | Uma condição que toda linha cumpre ([ou SQL](#checks-escritos-em-sql)) |
| `@one_of(a, b, …)` | um membro ou scalar | Um destes valores |
| `@min(n)`, `@max(n)`, `@range(min, max)` | um membro ou scalar | Limites, incluídos; um `range` com o mínimo acima do máximo é `ORM118` |
| `@min_exclusive(n)`, `@max_exclusive(n)` | um membro ou scalar | Limites, excluídos |
| `@min_length(n)`, `@max_length(n)` | um membro ou scalar | Comprimento: caracteres de um `String`, bytes de um `Bytes` |
| `@length(min, max)` | um membro ou scalar | Os dois limites do comprimento, como uma só constraint; um mínimo acima do máximo é `ORM118`, e `@length(n)` também |
| `@regex("…")` | um membro ou scalar | Um padrão (PostgreSQL) |
| `@column("…")` | um membro ou uma referência para um | O nome da coluna dele |
| `@stored` | um membro de uma `extension` de uma linha | A tabela [guarda o membro calculado](#um-membro-calculado-que-a-tabela-guarda) em uma coluna |
| `@foreign_key(name: "…")` | uma referência para um | O [nome da chave estrangeira dela](references-and-collections.md#chaves-estrangeiras) |
| `@table("…")`, `@table("…", schema: "…")`, `@table(schema: "…")` | uma entidade | O nome da tabela e do schema dela |
| `@schema("…")` | `module` | O schema do banco das tabelas dele |

- Em um membro ou em um scalar, uma annotation trata dele e não cita nenhum membro. No bloco `rules` de uma entidade,
  `primary` e `unique` dizem quais membros, e um `check` os cita na condição. Esses nomes são identificadores, e cada um
  é conferido (`ORM031`).
- `@length(1, 4096)` é uma constraint só, `CHECK (length(x) >= 1 AND length(x) <= 4096)`, com um nome, como uma tabela
  que já existe costuma ter (`octet_length` para `Bytes`). `@min_length(1) @max_length(4096)` são duas. O comprimento
  mínimo acima do máximo é um erro (`ORM118`).
- Toda constraint aceita `name: "…"`, o nome da constraint no banco. Argumentos nomeados vêm por último.
- As constraints e o `@column` de uma entidade abstrata e de um trait são herdados, assim como as constraints de um
  scalar próprio. O `@table` não: nenhum dos dois tem tabela.
- Uma chave primária composta pode citar referências obrigatórias, junto com outros membros. Uma referência a uma
  entidade assim tem [uma coluna para cada parte](references-and-collections.md#referências-a-uma-chave-composta). Uma
  chave de uma única referência não é suportada.
- Só `@check` e `@index` podem ser escritos duas vezes na mesma declaração, e um bloco `rules` pode ter várias regras
  `check`, `index`, `unique` e `policy`.
- Uma `query`, uma `mutation` e um `group` ainda não têm annotation.

Erros: `ORM036` uma annotation onde ela não tem sentido (inclusive uma depois do nome de uma entidade ou de um trait),
`ORM106` uma desconhecida, `ORM107` uma repetida, `ORM108` uma sem nada depois dela, `ORM109` argumentos errados.

### Um banco só

`database::thing` existe só naquele banco, e é escrito com `::`; os bancos são `postgres` e `sqlite`, e
nenhuma das duas palavras é reservada. Uma annotation pode ser escrita como `@postgres::name(…)` só quando muda o banco
sem mudar o C# nem o significado do modelo, por isso `@primary`, `@generated`, `@default`, `@concurrency` e `@unique`
nunca podem. Quatro nomes aceitam um banco: [`@check`](#checks-escritos-em-sql), como `@postgres::check` ou
`@sqlite::check`, [`@postgres::index`](#o-que-só-o-postgresql-tem), que não cria nada no SQLite,
[`@postgres::column_type`](custom-types-and-database-features.md#tipos-de-coluna) e
[`postgres::policy`](multi-tenancy.md), que é só uma regra de entidade; o SQLite recusa os dois últimos (`ORM391`,
`ORM358`). Um prefixo em qualquer outro é `ORM381`, um banco desconhecido é `ORM380`, e uma annotation desconhecida
depois de um prefixo é `ORM382`. Em uma migration, `postgres::sql { … }` e `sqlite::sql { … }` são SQL para um banco só
([migrations](migrations.md#blocos-sql)).

### Textos em uma annotation

Um texto em um schema vai para o banco como está escrito. O único escape é `\"`: uma barra invertida seguida de qualquer
outra coisa é uma barra invertida e aquele caractere, então `@default("a\nb")` guarda os quatro caracteres `a`, `\`,
`n`, `b`. Uma unit é diferente e lê `\"`, `\\`, `\n`, `\r` e `\t` ([queries e mutations](queries.md)).

Um schema não os decodifica porque os textos dele são a definição do banco. `@regex` e `@check` carregam padrões cujas
barras invertidas significam algo para o banco, uma regra só vale para todo texto de um schema, de modo que um `@check`
e um `@default` dizem o mesmo valor com o mesmo texto, e decodificar mudaria em silêncio as colunas e as constraints de
um banco existente. Para colocar uma quebra de linha em um valor, escreva-a como quebra de linha dentro das aspas. Uma
linha que termina em `CR LF` coloca os dois caracteres no valor.

### Da sintaxe anterior

Versões anteriores escreviam constraints e nomes no banco em blocos, depois de nomes e, mais tarde, como annotations na
frente de um membro, de um scalar ou de um módulo. Essas formas não passam mais no build: cada uma é um `ORM105` que
mostra o texto novo. O mesmo vale para `@order_by` e `@key`, que agora são opções da coleção deles. Para reescrever
arquivos (`.goql`, GoodbQL em strings de C# e blocos de código em Markdown), execute a partir de um checkout deste
repositório:

```bash
dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
```

Ele mantém comentários e linhas em branco, e lista o que não conseguiu converter. Também reescreve arquivos `.goml`, e
avisa quando o hash de uma migration mudou; `goodb migration lock` grava então o hash no lock. Um arquivo já convertido
fica como está.

| Antes | Agora |
| --- | --- |
| `@primary id: Uuid;` | `id: Uuid @primary` |
| `@max_length(3) scalar Code extending String;` | `scalar Code extending String @max_length(3)` |
| `@schema("public") module sales;` | `module sales @schema("public")` |
| `id: Uuid { constraint primary; }` | `id: Uuid @primary` |
| `name: String { constraint unique as user_name; }` | `name: String @unique(name: "user_name")` |
| `age: Int { constraint range(min = 0, max = 130); }` | `age: Int @range(0, 130)` |
| `email: String { annotation column("mail"); }` | `email: String @column("mail")` |
| `scalar Code extending String { constraint max_length(3); }` | `scalar Code extending String @max_length(3)` |
| `entity E { … constraint unique on (a, b); }` | `entity E { … rules { unique(a, b) } }` |
| `entity E { … constraint check (a < b) as ordered; }` | `entity E { … rules { check(a < b, name: "ordered") } }` |
| `entity E db("legacy", "tb_e") { … }` | `@table("tb_e", schema: "legacy") entity E { … }` |
| `@order_by(a, b desc) lines: List<Line>;` | `lines: List<Line>(order: [a, b desc])` |
| `@key(code) prices: Map<String, Price>;` | `prices: Map<String, Price>(key: code)` |
| `module sales db("public");` | `module sales @schema("public")` |
| `@unique(a, b) entity E { … }` | `entity E { … rules { unique(a, b) } }` |
| `@check(a < b, name: "ordered") entity E { … }` | `entity E { … rules { check(a < b, name: "ordered") } }` |
| `@postgres::policy(…) entity E { … }` | `entity E { … rules { postgres::policy(…) } }` |
| `select a { id, title }` | `select a { id; title }` (ou em linhas separadas) |
| `unique(a, b, nulls: same)` | `unique(a, b, distinct_nulls: false)` |

## Check constraints

`@check(…)` aceita os mesmos [predicados](queries.md#predicados) que `where`, sobre os membros da entidade, sem
parâmetros. Diferentemente de `where`, aceita um literal de texto para uma data, uma hora ou um UUID, que o banco lê. Um
`=` sozinho não é aceito.

Um `check` também calcula: `+ - * / %` e `& | ~` sobre números inteiros, e `+ - * /` sobre `Double`, e
[os dias de um `Date`](queries.md#dias-de-uma-data): `check(last_day - first_day >= 1)`. Um instante aceita
[uma duração](queries.md#horas-minutos-e-segundos-de-um-instante): `check(until >= starts + minutes(5))`. `&` e `|` ligam
entre a comparação e `+ -`, como os dois bancos os leem, então `n & 1 == 0` é `(n & 1) == 0`. O que os dois bancos
calculariam de forma diferente é recusado (`ORM132`): aritmética sobre um `Decimal` ou um `Float` (o SQLite calcula os
dois de outro jeito), `%` de um número com fração, `+` de dois textos, uma expressão que não é uma condição, e
`like` e `? :`. Um `check` também não lê as partes de uma data ou de um instante (`at.year`), nem o
interior de um `Json`: escreva isso em [SQL](#checks-escritos-em-sql). Um texto que não passa no parse é um erro de
sintaxe (`ORM001`, `ORM020`). Um [schema que roda só no
PostgreSQL](custom-types-and-database-features.md#um-schema-que-roda-só-no-postgresql) calcula mais.

Um `check` chama `upper`, `lower`, `trim`, `length`, `contains`, `starts_with` e `ends_with`, com
[o significado que eles têm em uma query](queries.md#texto):

```goql
entity Member {
  id: Uuid @primary
  name: String @check(name == trim(name) && length(name) > 0)
  email: String @check(contains(email, "@") && !ends_with(email, "@"))
  code: String @check(starts_with(code, "BR-"))
}
```

- **Além destas e das três durações, nenhuma função é chamada ali** (`ORM374`), e `now()` é `ORM132`. Uma do seu módulo também não: uma que tem um destes
  nomes, como `function lower(…)` ou `function minutes(…)`, [vem primeiro](queries.md#as-funções-da-linguagem), então o build recusa `lower(email)` e
  pede `std.lower(email)`.
- **`lower` e `upper` do SQLite mudam só as letras ASCII**, como em uma query e em um índice. `É` passa em
  `@check(email == lower(email))` no SQLite, e o PostgreSQL, que segue a collation do banco, a recusa. O build avisa disso
  (`ORM066`), exceto onde só o PostgreSQL tem o check.
- `%` e `_` no texto procurado são eles mesmos, e maiúsculas e minúsculas são diferentes.

Um check passa quando a condição é desconhecida, que é o que um valor ausente faz de uma comparação: uma linha sem
`level` passa em `@check(level <= 5)`. `??` diz quanto vale um valor ausente, com a regra do
[`??`](queries.md#escolhas): `@check((level ?? 0) <= 5)`. Um `??` sobre um `Decimal` ou um `Float` é `ORM132`, porque o
SQLite o compararia de um jeito diferente da coluna; uma `postgres::policy` e um schema só de PostgreSQL o aceitam.

Um check calcula nos tipos que o C# dá, então `b * b` sobre duas colunas `Byte` ou `Short` é um `Int`, e `n + 0.5` sobre
um `Long` é um `Double`. Onde o PostgreSQL calcularia em um tipo mais estreito, ou de forma exata, a definição declara o
tipo (`CAST("b" AS integer) * "b"`), e só ali. `EnsureCreated` e as migrations deixam como está uma constraint que
existe, mesmo quando uma versão posterior do Goodb a escreveria de outro jeito: substitua-a com um bloco `sql`. Números
inteiros escritos juntos continuam inteiros, como em C#: `price >= 1 + 2` compara com 3, e `1 / 2` é 0. Um cálculo entre
eles que [sai do tipo](queries.md#cálculos-com-literais) é recusado (`ORM132`).

Uma divisão por uma coluna não é igual nos dois bancos. Onde `d` é 0, `n / d > 0` ou `n % d > 0` faz a instrução falhar
no PostgreSQL, enquanto o SQLite calcula NULL, que um check aceita. Acrescente `d != 0` à condição para recusar a linha:
o PostgreSQL ainda pode relatar primeiro a divisão, então o erro é diferente, mas os dois recusam.

Um literal comparado com um `DateTime` ou um `Decimal` segue as regras desses tipos, abaixo.

### Checks escritos em SQL

O que o GoodbQL não consegue dizer é escrito em SQL, e isso é declarado com `language: "sql"`:

```goql
entity Invoice {
  id: Long @primary
  code: String
  amount: Int @postgres::check(amount > 0, name: "positive")
  issued_at: Date
  due_at: Date

  rules {
    check(issued_at <= due_at, name: "invoice_dates")
    check("replace(code, ' ', '') = code", language: "sql", name: "code_no_spaces")
    postgres::check("code ~ '^[0-9]+$'", language: "sql", name: "code_digits")
  }
}
```

- **Sem `language:`, a condição é GoodbQL**, que o build confere. Escreva-a sem aspas, como no check `invoice_dates`;
  `@check("amount > 0")` significa a mesma coisa. `language:` aceita `"goql"`, o padrão, e `"sql"` (`ORM500`).
- **SQL é um texto** (`ORM501`) e precisa ter um `name:` (`ORM502`). O texto é escrito na definição como está, com `\"`
  lido como uma aspa, entre parênteses. O Goodb não o lê: só recusa o que sairia dos parênteses, um parêntese sem par,
  um `;` ou um comentário fora de aspas, ou um texto entre aspas que não é fechado (`ORM503`). Ele cita colunas, não
  membros.
- **Um SQL que o banco recusa é descoberto quando a migration é executada**, ou quando o `EnsureCreated` cria a tabela,
  e não pelo build. `@check` sem prefixo entrega o mesmo texto aos dois bancos, então os dois precisam entendê-lo.
- **Um prefixo restringe um check a um banco só**, qualquer que seja a linguagem: `@postgres::check`, `@sqlite::check`.
  Um nome pode ser escrito uma vez para cada banco, para uma regra que cada um escreve à sua maneira; fora isso, um nome
  repetido é `ORM032`.
- Ele fica em `rules` de uma entidade, de uma entidade abstrata ou de um trait, e em um membro, onde o SQL ainda precisa
  citar a coluna. Não fica em um `scalar` (`ORM504`), cujos membros têm colunas com nomes diferentes.
- Renomear uma coluna deixa o SQL como foi escrito: veja [migrations](migrations.md#checks-escritos-em-sql).

## Nomes de constraints

Uma constraint recebe o nome dado com `name: "…"` na annotation dela. Sem isso, o gerador a nomeia
`{table}_{column}_{kind}`. O PostgreSQL mantém 63 bytes de um nome, então um nome gerado mais longo mantém o começo e o
tipo da constraint, com um hash do nome inteiro entre os dois. Um nome dado com `name:` é usado como escrito, então dois
que são iguais nos primeiros 63 bytes são um nome só e um erro de build (`ORM032`). O mesmo vale para duas colunas de
uma entidade, entre elas a chave de uma referência (`owner_id`), e para duas tabelas de um módulo (`ORM013`). Um projeto
[só de SQLite](custom-types-and-database-features.md#um-schema-que-roda-só-no-sqlite) distingue colunas e tabelas pelo
nome inteiro.

Duas constraints de uma tabela podem chegar ao mesmo nome gerado, como acontece com dois `check`s declarados em uma
entidade. Uma que repete outra é deixada de fora. Quando elas dizem coisas diferentes, é um erro de build (`ORM032`), e
uma delas precisa de um `name:`. O gerador não as numera, porque um número mudaria com a ordem das declarações.

Um `unique` sobre as colunas da chave não acrescenta nada, e o PostgreSQL mantém uma constraint só para os dois, então
ele é deixado de fora. Quando um membro declara a chave sem nome e o `unique` tem um, a chave fica com esse nome.

Uma tabela criada antes de os nomes serem encurtados guarda o nome longo cortado pelo PostgreSQL. Uma migration que
renomeia ou remove uma constraint assim a procura por esse nome cortado. O `EnsureCreated` não acrescenta constraint a
uma tabela que existe.

## Índices

```goql
entity User { id: Long @primary }

entity Ticket {
  id: Long @primary
  tenant_id: Long
  created_at: DateTime
  status: String
  venue: String
  name: String
  deleted_at: DateTime?
  email: String @index
  owner: User @index

  rules {
    index(tenant_id, created_at desc)
    index(status, where: status == "open", name: "ix_ticket_open")
    unique(venue, name, where: deleted_at is null)
  }
}
```

`@index` não muda nada no C# nem no significado de uma query. Ele é criado nos dois bancos, pelo `EnsureCreated` e pelas
[migrations](migrations.md#índices).

- No bloco `rules` de uma entidade, `index` cita os membros na ordem do índice, cada um seguido de `asc` ou `desc` se
  você quiser. Depois do tipo de um membro, `@index` indexa só aquele membro e não cita nenhum. Uma `abstract entity` e
  um `trait` dão os índices deles a quem os estende, cada um sobre a própria tabela.
- Uma referência vale pelas colunas dela. Uma coleção de valores é uma coluna e pode ser um membro; uma coleção de
  entidades e um `JsonText`, que o PostgreSQL não ordena, não podem (`ORM508`), e um membro citado duas vezes também
  não. Um projeto só de SQLite pode indexar um `JsonText`.
- `reference.part` é a coluna que a referência guarda para uma parte do alvo dela e nenhuma outra, como em [uma
  chave](references-and-collections.md#uma-chave-nomeia-todas-as-colunas-que-tem): `index(room.id, day)`, e
  `unique(tenant_id, room.id, day, where: cancelled_at is null)`. O `include:` aceita apenas membros inteiros
  (`ORM510`).
- Uma coluna que vários membros trazem, como [referências que
  compartilham](references-and-collections.md#referências-que-compartilham-membros-do-dono) um tenant, fica no índice
  uma vez, na primeira posição dela. Um membro que não acrescenta coluna é recusado (`ORM508`): escreva
  `index(tenant_id, child)`, e não `index(child, tenant_id)`, nem `index(room, room.id)`.
- `where:` indexa só as linhas que cumprem uma condição, escrita como a de um [`@check`](#check-constraints) sem aspas.
  Ela lê os membros da entidade, e uma parte da chave de uma referência que a entidade guarda, como um
  [check](#check-constraints) faz: `index(room.id, day, where: room.id is not null)`. Qualquer outro caminho através de
  uma referência, uma subquery, um parâmetro, `now()` e `session.` são recusados (`ORM509`), como os bancos os
  recusam.
- O que o GoodbQL não consegue dizer é escrito em SQL, como em um [check](#checks-escritos-em-sql):
  `index(at, where: "deleted_at IS NULL", language: "sql", name: "ix_live")` em `rules`, e o mesmo em
  `unique(…, where:)`. Ele cita colunas, aceita um `name:` (`ORM502`), e quem o lê é o banco, não o build. Uma coluna
  renomeada deixa o texto como estava: remova o índice e acrescente-o com o nome novo naquela migration, ou o SQLite se
  recusa a construir a tabela de novo. Um índice desses em um `trait` que duas entidades estendem teria o mesmo nome
  duas vezes (`ORM032`).
- Os membros não têm `nulls first` nem `nulls last`: cada banco mantém o próprio lugar para NULL.
- Um membro pode ser [a chamada de uma função](#um-índice-sobre-uma-função). Não há outras expressões, nem classes de
  operadores, nem forma para uma collation: um índice com alguma dessas coisas é feito em `postgres::sql`.
- Um nome que não é dado é `{table}_{columns}_idx`, com o nome de uma função antes das colunas que ela lê, cortado em 63
  bytes, com um hash, onde não cabe. No SQLite, que tem um conjunto só de nomes para o arquivo inteiro, o nome derivado
  de um índice de uma tabela sem `@table` começa com o módulo, como o da tabela. Duas declarações que dizem a mesma
  coisa são um índice só; duas que dizem coisas diferentes e teriam o mesmo nome são `ORM032`, e uma delas precisa de
  `name:`.
- O `EnsureCreated` cria, em uma tabela que existe, os índices que faltam pelo nome, e deixa os outros. Ele falha, e não
  faz nada, onde uma tabela assim não tem coluna para um deles ou contém linhas que um `unique` parcial recusa. Para
  cada índice que falta, o PostgreSQL exige que se seja o dono da tabela, e retém as escritas nela até o
  `EnsureCreated` terminar: onde isso importa no início de uma aplicação, use migrations.
- O Goodb não cria nenhum índice que o schema não diga, nem mesmo para uma [chave
  estrangeira](references-and-collections.md#chaves-estrangeiras).

### Índices unique parciais

`unique(…, where: …)` em `rules` diz que não há duas linhas iguais entre as que cumprem a condição. É um índice, e **não
uma constraint**: nenhuma chave estrangeira, chave de `Map` ou `GetAsync` se apoia nele. Não aceita `desc`, o nome
derivado dele termina em `_key`, e `primary` não aceita `where:`.

Um [upsert](mutations.md#upsert-matched-by--else) pode citar os membros dele depois de `matched by`; o build escreve a
condição do índice.

### Um índice sobre uma função

Um membro de `index(…)`, `postgres::index(…)` e `unique(…)` pode ser a chamada de `upper`, `lower`, `trim` ou `length`,
que não precisam de declaração, ou de uma
[função que o schema declara](custom-types-and-database-features.md#funções-do-banco-de-dados), de modo que o banco encontre
ou recuse linhas pelo resultado dela:

```goql
entity Account {
  id: Long @primary
  email: String
  name: String
  opened_on: Date
  closed_at: DateTime?

  rules {
    unique(lower(email), where: closed_at is null)
    index(lower(name) desc, opened_on)
  }
}
```

Isso cria `CREATE UNIQUE INDEX … ON "account" (lower(email)) WHERE …`: `Ada@x.org` e `ada@x.org` são um endereço só. Uma
query usa o índice quando escreve a mesma chamada, `where lower(a.email) == lower(email)`. Sob uma policy o PostgreSQL não o usa:
veja [um índice sobre uma chamada e uma policy](multi-tenancy.md#um-índice-sobre-uma-chamada).

- Os argumentos são membros de valor da entidade e literais. Uma operação, outra chamada, um valor da sessão e uma parte
  de uma referência são recusados (`ORM692`): declare uma única função do banco que faça tudo. `sent_at ?? created_at`
  também é uma operação dessas: crie uma função `IMMUTABLE` que faça isso e declare-a como
  `function first_of(a: DateTime?, b: DateTime): DateTime = postgres::"public.first_of", sqlite::"coalesce"`. Uma
  referência, uma coleção de entidades, um tipo errado e uma chamada que não lê nenhum membro são `ORM508`.
- Um membro que pode ser nulo precisa de um parâmetro com `?` onde a função é declarada, como em
  `function initials_of(name: String?): String? = "initials"`. As da linguagem o aceitam como ele é. Dois nulos são dois valores, a menos que o índice diga
  [`distinct_nulls: false`](#nulos-que-são-iguais).
- Um `unique` sobre uma chamada é um índice, e **não uma constraint**, como um com `where:`: nenhuma referência, chave
  de `Map` ou `GetAsync` se apoia nele, e `matched by` não o cita. Só `else discard` o encontra.
- **A função precisa dar o mesmo resultado para o mesmo valor**, e o build não tem como saber se ela faz isso. O
  PostgreSQL recusa, quando o índice é criado, uma que não seja `IMMUTABLE`. No SQLite, uma que o seu programa registra
  precisa ser [registrada como determinística](custom-types-and-database-features.md#no-sqlite)
  (`isDeterministic: true`), em toda conexão que escreve na tabela. Uma que não seja determinística, ou que não exista,
  é recusada quando o índice é criado: dê ao `EnsureCreatedAsync` um data source que a registre. O `migration apply` não
  tem nenhuma função da sua aplicação, então nele um índice só pode ser sobre as que o SQLite tem.
- **O `lower` do SQLite muda apenas as letras ASCII**: `É` e `é` continuam sendo dois valores ali e são um só no
  PostgreSQL, que segue a collation da coluna. Registre uma função sua, e
  declare-a, onde isso importa.
- O SQLite compara como texto um `Decimal` que uma função dá, então um `unique` sobre um deles é recusado onde o projeto
  tem SQLite (`ORM508`).
- A função precisa de um nome para cada banco que tem o índice: escreva `postgres::index(…)` para uma que só o
  PostgreSQL tem.

### Um índice sobre um membro calculado

Um membro que uma [`extension`](advanced-units.md#membros-calculados-de-um-tipo) calcula da linha é citado em `index(…)`,
`postgres::index(…)` e `unique(…)` como um armazenado, sozinho ou ao lado de outros:

```goql
entity Sale {
  id: Int @primary
  total: Decimal
  discount: Decimal?
  code: String

  rules {
    index(net desc, id)
    unique(short_code)
  }
}

extension Sale {
  net: Decimal { this.total - (this.discount ?? 0) }
  short_code { trim(this.code) }
}

query sales_above(least: Decimal) {
  from s in Sale
  where s.net > least
  select { s.id; s.net }
}
```

Isso cria `CREATE INDEX … ON "sale" (("total" - coalesce("discount", 0)) DESC, "id")`. O índice e a query têm um texto só, com os
literais do corpo nele, então o PostgreSQL busca pelo índice também sob um plano genérico.

- **O corpo precisa dar o mesmo para a mesma linha.** Um que lê `now()`, aqui ou no que ele chama, é recusado (`ORM508`). Um que
  chama uma função do banco segue o que vale para [um índice sobre uma função](#um-índice-sobre-uma-função): o PostgreSQL recusa uma
  função que não é `IMMUTABLE`, e o SQLite uma que não é determinística, quando o índice é criado. `@pure` não promete índice, e deixa um corpo ler a chamada duas vezes.
- Um corpo que um índice não pode guardar é `ORM508`, que diz o quê dele. No SQLite isso inclui uma comparação de dois `Decimal`, como
  `this.net > 50`, e `ends_with`, que o SQLite calcula em uma consulta própria: escreva `postgres::index(…)` onde só o PostgreSQL precisa dele, ou guarde o valor em um membro.
- Um `unique` sobre um deles é um índice e **não uma constraint**, como um sobre uma chamada: nenhuma referência, chave de `Map` ou
  `GetAsync` se apoia nele, e `matched by` não o cita. `else discard` sem `matched by` o encontra.
- `primary`, `where:` e as `rules` de uma view materializada não citam membros calculados. `include:` aceita um que a tabela
  [guarda](#um-membro-calculado-que-a-tabela-guarda).
- Como com uma chamada, o PostgreSQL pode não buscar por ele para um role que uma policy restringe: veja
  [um índice sobre uma chamada e uma policy](multi-tenancy.md#um-índice-sobre-uma-chamada). Ele busca quando a tabela guarda o membro.
- **Uma mudança do corpo precisa de uma migration**, que cria o índice de novo:
  [Índices sobre membros calculados](migrations.md#índices-sobre-membros-calculados). Até ela ser aplicada as linhas estão certas, e o
  índice não é usado na busca.

### Um membro calculado que a tabela guarda

`@stored` depois do nome de um membro calculado, ou depois do tipo dele, faz dele uma coluna que o banco calcula quando a linha é
escrita:

```goql
entity Payment {
  id: Int @primary
  created_at: DateTime
  paid_at: DateTime?

  rules {
    index(moment desc, id)
  }
}

extension Payment {
  moment @stored { this.paid_at ?? this.created_at }
}

query payments_since(start: DateTime) {
  from p in Payment
  where p.moment >= start
  order by p.moment descending
  select p { id; moment }
}
```

```sql
"moment" timestamp with time zone GENERATED ALWAYS AS (COALESCE("paid_at", "created_at")) STORED NOT NULL
```

É o mesmo membro. Pôr ou tirar o `@stored` não muda nenhuma unit e nenhum resultado: o que lê o membro lê a coluna. `select p` não o
traz, o tipo em C# não o tem, e nenhum comando o escreve. O que muda é onde o trabalho é feito. Sem ele, cada leitura calcula o valor;
com ele, a tabela é maior, e uma escrita o calcula uma vez. Use-o onde

- um índice sobre o membro precisa servir a uma role que uma [policy](multi-tenancy.md#um-índice-sobre-uma-chamada) restringe;
- `postgres::index(…, include: moment)` deve dar o valor sem ler a tabela;
- o membro é caro de calcular e é lido com frequência.

O que ele aceita:

- **A extension é de uma entidade, de uma `abstract entity` ou de um `trait`**, e toda tabela que ganha a coluna é do módulo que escreve a
  extension. Sobre uma `view`, um `record`, um tipo de valor ou uma entidade externa é `ORM710`.
- **O corpo é um que [um índice](#um-índice-sobre-um-membro-calculado) aceita**, pelas mesmas regras: sem `now()`, sem valor de sessão,
  sem outra linha, sem fuso horário. O que um banco do projeto não consegue guardar é `ORM710`, que diz qual banco. Ele pode ler outro
  membro que a tabela guarda.
- A coluna tem o tipo do membro, e é `NOT NULL` onde o membro sempre tem um valor. `@column("…")` ao lado de `@stored` dá um nome a ela.
- No PostgreSQL a coluna recebe o que o corpo dá como está. Sobre uma `String` em uma coluna `citext` ou `char(n)`, que compara de outro
  jeito, ou um `Uuid` em uma coluna `text`, é `ORM710`. Um tipo de número por outro é aceito.
- Um `check`, uma `policy`, uma chave, `matched by` e `returning` não aceitam membros calculados, com ou sem `@stored`.

Outro corpo cria a coluna de novo, o que escreve a tabela inteira: veja
[Membros calculados que a tabela guarda](migrations.md#membros-calculados-que-a-tabela-guarda). Uma coluna calculada que não é guardada
(`VIRTUAL`) não pode ser dita.

### Nulos que são iguais

Dois nulos são dois valores para um `unique`, então ele aceita qualquer quantidade de linhas sem o membro. `distinct_nulls: false`
faz deles um só:

```goql
entity Product {
  id: Long @primary
  shop: Int
  code: String?

  rules {
    unique(shop, code, distinct_nulls: false)
  }
}
```

Uma loja tem um único produto sem código, e o segundo é recusado. O nulo continua diferente de qualquer valor, inclusive
do texto vazio.

- O PostgreSQL cria `CREATE UNIQUE INDEX … (shop, code) NULLS NOT DISTINCT`, o que **exige o PostgreSQL 15**. Um mais
  antigo responde com um erro de sintaxe em `NULLS`: o `migration apply` e o `EnsureCreatedAsync` falham nele, e a
  migration não deixa nada para trás. O SQLite cria `… (shop, ifnull(code, ''), code IS NULL)`, em qualquer versão, e
  não pesquisa por `code` com ele. Essa expressão compara texto de forma exata, qualquer que seja a collation que uma
  tabela que o Goodb não criou dê à coluna.
- Pelo menos um membro da chave precisa ser opcional: sobre membros que sempre têm valor, não muda nada, e é um erro
  (`ORM510`).
- Ele fica ao lado de `where:`, de `name:` e da chamada de uma função, cujo nulo também é um valor só. `index(…)` não o
  aceita.
- `distinct_nulls: true` diz o que um `unique` é sem ele, e não muda nada. Mesmo sobre um único membro ele é escrito em
  `rules`, e não no `@unique` do membro (`ORM624`).
- É um índice, e **não uma constraint**, nos dois bancos, como um com `where:`: nenhuma referência, chave de `Map` ou
  `GetAsync` se apoia nele.
- Um [upsert](mutations.md#upsert-matched-by--else) cita um que não tenha a chamada de uma função: `matched by p.shop, p.code` encontra a linha sem código quando
  o código está ausente. O `==` de um `where` continua sem encontrar linha alguma com um valor ausente.
- Ele garante tudo o que um `unique` sem o argumento garante sobre os mesmos membros, então um dos dois basta: os dois juntos são um
  aviso naquele sem o argumento (`ORM705`). Onde o SQLite precisa buscar pelos membros, acrescente um `index(…)`.

### O que só o PostgreSQL tem

```goql
entity Event {
  id: Long @primary
  venue: String
  status: String
  name: String
  tags: List<String> @postgres::index(using: "gin")

  rules {
    postgres::index(venue, include: (status, name))
  }
}
```

`using:` é `"btree"`, `"hash"`, `"gin"`, `"gist"` ou `"brin"`, e `include:` é um membro, ou membros entre parênteses,
que o índice carrega sem ordenar por eles. O SQLite não cria nada para um `postgres::index`. O build recusa (`ORM510`)
`desc` com um método que não seja `btree`, vários membros com `hash`, `include:` com um método que não seja `btree` nem
`gist`, um membro cujas colunas estão todas na chave do índice e que está no `include:`, `using:` ou `include:` em um
`index` ou um `unique` sem o prefixo `postgres::`, e `sqlite::index`. Se o método consegue indexar o tipo de uma coluna
fica a cargo do PostgreSQL: `gin` sobre um `String`, por exemplo, precisa de uma extensão.

### Períodos que não se sobrepõem

Duas reservas de uma sala não podem ocupá-la ao mesmo tempo. Um `unique` recusa só horários iguais; `postgres::no_overlap`
recusa dois períodos que têm um momento em comum:

<!-- example:name booking -->
<!-- example:property GoodbDatabases=PostgreSql -->
```goql
postgres::extension btree_gist

entity Room { id: Uuid @primary; name: String }

entity Booking {
  id: Uuid @primary
  room: Room
  starts: DateTime
  ends: DateTime
  cancelled_at: DateTime?

  rules {
    check(starts < ends)
    postgres::no_overlap(starts, ends, per: room, where: cancelled_at is null)
  }
}
```

```sql
CONSTRAINT "booking_room_id_starts_ends_excl"
  EXCLUDE USING gist ("room_id" WITH =, tstzrange("starts", "ends") WITH &&) WHERE ("cancelled_at" IS NULL)
```

- **Só no PostgreSQL.** O SQLite não consegue recusar períodos que se sobrepõem, e um teste nele passaria com uma sala
  reservada duas vezes. Por isso, um projeto cujo `GoodbDatabases` tem `Sqlite`, sozinho ou não, não compila com a regra
  (`ORM036`).
- O início e o fim são dois membros do mesmo tipo: `DateTime`, `LocalDateTime` ou `Date`, ou um `scalar` sobre ele.
- **O fim é exclusivo**, para todos os tipos: uma reserva começa quando a outra termina. Um `Date` não é exceção: quem sai no
  dia 12 libera o dia 12. Onde o último dia pertence ao período, como em férias ou em um aluguel por dia, escreva
  [`includes_end: true`](#um-período-que-tem-o-seu-último-dia): sem ele, 10 a 12 e 12 a 14 seriam ambos aceitos.
- **Ela precisa de `check(starts < ends)`** nas `rules` da entidade, ou trazido por um trait ou por uma entidade abstrata
  (`ORM036`). Um período sem duração não se sobrepõe a nada, então dois deles seriam ambos aceitos. `check(ends > starts)`
  conta, e também um lado de um `&&`; `<=` (sem `includes_end: true`), um lado de um `||` e um check em SQL não contam.
- **Um fim ausente é não ter fim**: a linha vale do início em diante. Um início ausente valeria desde sempre, então o início é
  obrigatório, a não ser que a regra deixe essas linhas de fora: `where: starts is not null`.
- `per:` diz o que dois períodos têm em comum para serem comparados: um membro, ou vários entre parênteses,
  `per: (hall, seat)`. Uma referência vale por todas as colunas dela, e uma parte só dela não é aceita. Uma coleção, um `Json`
  e uma coluna `citext` são recusados (`ORM508`). Uma linha sem valor ali não se sobrepõe a nenhuma. Sem `per:`, nenhum par de
  períodos da tabela pode se sobrepor.
- `per:` precisa da extensão [`btree_gist`](custom-types-and-database-features.md#extensões-do-postgresql), em qualquer
  schema: `postgres::extension btree_gist`. Sem `per:`, nenhuma é necessária.
- `where:` é o de um índice, inclusive em SQL: `where: "…", language: "sql", name: "…"`. O check vale para todas as linhas,
  também para uma reserva cancelada.
- O nome é `{table}_{per}_{start}_{end}_excl`, ou o de `name:`.
- `EnsureCreatedAsync` cria a regra com a tabela, e não a acrescenta a uma tabela que já existe: uma
  [migration](migrations.md#períodos-que-não-se-sobrepõem) faz isso.

`UNIQUE (room_id, period WITHOUT OVERLAPS)` do PostgreSQL 18 é outra coisa: é sobre uma única coluna de um tipo range.

**Escrevendo.** Uma linha recusada é a exceção do driver, como em um `unique`: `PostgresException` com `SqlState` `23P01`
(`PostgresErrorCodes.ExclusionViolation`) e o nome da constraint. Uma que o check recusa é `23514`. A regra não é uma chave:
`matched by` não pode citá-la, então `else keep` e `else update` não respondem por ela, e um upsert por outra chave que se
sobrepõe falha com `23P01`. `else discard` sem `matched by` a cobre, e é como se reserva uma sala se ela estiver livre:

<!-- example:uses booking -->
<!-- example:property GoodbDatabases=PostgreSql -->
```goql
# Null where the room is taken.
mutation book_if_free(id: Uuid, room: Uuid, starts: DateTime, ends: DateTime) {
  insert Booking b { b.id = id; b.room.id = room; b.starts = starts; b.ends = ends }
  else discard
  returning b
}
```

Ele não diz qual regra foi encontrada, e não cobre o check. De uma lista, fica a primeira de duas que se sobrepõem.

**Dois inserts simples que disputam um mesmo período livre podem acabar em um deadlock**: o PostgreSQL responde a um deles com
`40P01` no lugar de `23P01`, depois de esperar o seu `deadlock_timeout`. Uma linha fica em todos os casos. Há duas formas de
não ter nenhum. Uma é `else discard`. A outra é bloquear antes a linha do pai, na mesma transação:

<!-- example:uses booking -->
<!-- example:property GoodbDatabases=PostgreSql -->
```goql
query lock_room(id: Uuid) {
  from r in Room
  where r.id == id
  lock r to delete
  select one r
}
```

Chame `lock_room` e depois o insert. Quem reserva a mesma sala espera um pelo outro, e quem reserva outras salas não espera. A
regra continua necessária: ela vale onde alguém esquece o bloqueio.

**Movendo.** Cada linha é verificada no momento em que é escrita, então duas reservas não trocam de lugar em dois updates, e um
`update` que adia em uma hora duas reservas adjacentes é recusado. Em uma transação, mova a primeira para um momento distante,
depois a segunda para o lugar dela, e então a primeira para onde estava a segunda. Para mover muitas, todas vão para longe e
voltam.

**Lendo.** `where b.room == room && b.starts < ends && b.ends > starts` encontra o que ocupa uma sala, e **não usa o período do
índice**: o índice encontra a sala, e todas as reservas dela são lidas. Isso é pouco para as reservas de uma sala, e é a tabela
inteira onde nenhuma sala é informada.

#### Um período que tem o seu último dia

Férias do dia 10 ao dia 12 ocupam também o dia 12. `includes_end: true` diz isso:

<!-- example:property GoodbDatabases=PostgreSql -->
```goql
postgres::extension btree_gist

entity Person { id: Uuid @primary; name: String }

entity Leave {
  id: Uuid @primary
  person: Person
  first_day: Date
  last_day: Date

  rules {
    check(first_day <= last_day)
    postgres::no_overlap(first_day, last_day, per: person, includes_end: true)
  }
}
```

```sql
CONSTRAINT "leave_person_id_first_day_last_day_excl"
  EXCLUDE USING gist ("person_id" WITH =, daterange("first_day", "last_day", '[]') WITH &&)
```

- 10 a 12 e 12 a 14 se sobrepõem, e 10 a 12 e 13 a 13 não. Um fim ausente é não ter fim, como sem a opção.
- É para dois membros `Date`, ou de um `scalar` sobre ele. Com um `DateTime` ou um `LocalDateTime` é `ORM036`: duas reservas em
  que uma termina quando a outra começa colidiriam.
- Precisa de `check(first_day <= last_day)`, e `<` também conta. Um período de um dia tem o mesmo dia duas vezes.
- `includes_end: false` significa o mesmo que não escrevê-lo.
- O nome derivado é o mesmo com e sem ela, então duas regras sobre os mesmos membros precisam de um `name:` (`ORM032`).

## DateTime

Um `DateTime` é um **instante, em UTC**, nos dois bancos e em todos os caminhos: parâmetros, literais, `now()`,
entidades, shapes e coleções.

- **Escrita.** Um valor `Utc` é gravado como está e um valor `Local` é convertido para UTC. Um valor `Unspecified` não
  diz que instante é: ele lança `ArgumentException` antes de qualquer coisa ser enviada. Diga o que ele é com
  `DateTime.SpecifyKind(value, DateTimeKind.Utc)` ou `DateTimeKind.Local`.
- **Leitura.** Todo valor volta com `Kind = Utc`.
- **Precisão.** Microssegundos: os dígitos mais finos são cortados, nos dois bancos. O último microssegundo do ano 9999
  representa `DateTime.MaxValue`, que o PostgreSQL guarda como `infinity`; um limite de uma constraint que é cortado
  para ele significa o mesmo, para `DateTime` e `LocalDateTime`.
- **Literais** dizem o offset, como `"2024-01-31T13:45:00Z"` ou `"2024-01-31T10:45:00-03:00"`, em uma atribuição e em
  uma constraint. Qualquer outra coisa é um erro de build (`ORM046`).
- **Armazenamento.** `timestamptz` no PostgreSQL. No SQLite, `TEXT` no formato fixo `yyyy-MM-dd HH:mm:ss.ffffff` (UTC,
  sem offset), de modo que a ordem dos textos é a ordem dos instantes. `now()` produz o mesmo formato, com a
  precisão de milissegundo do relógio do SQLite.

Para uma data e hora do dia sem fuso, como um compromisso ou um horário de funcionamento, use `LocalDateTime`.

### Valores gravados por versões anteriores

- **Valores escritos a partir da hora local continuam errados.** Versões anteriores gravavam um valor `Local` ou
  `Unspecified` como a hora do relógio dele, sem converter. Nada no banco distingue essas linhas, então o Goodb não as
  altera: elas são lidas como UTC. Se você sabe quais linhas são e que fuso as escreveu, corrija-as por conta própria.
- **Texto do SQLite com outra largura.** Linhas antigas são lidas corretamente, mas filtros, ordenação e unicidade
  comparam os textos, e `2024-01-01 10:00:00` não é o mesmo texto que `2024-01-01 10:00:00.000000`: um filtro por
  igualdade não acha a linha, e `>=` deixa de fora uma linha que está exatamente no limite. Reescreva as linhas antigas,
  uma vez para cada coluna `DateTime` (a tabela da entidade `Meeting` do módulo `calendar` é `calendar.meeting`):

```sql
UPDATE "calendar.meeting"
SET "at" = substr(CASE WHEN length("at") = 19 THEN "at" || '.' ELSE "at" END || '000000', 1, 26)
WHERE "at" GLOB '????-??-?? ??:??:??*' AND substr("at", 20) NOT GLOB '*[^.0-9]*';
```

Um texto com um `T` ou um offset não foi escrito pelo Goodb a partir de um parâmetro `DateTime`, então a instrução não
mexe nele.

- **Constraints.** Um `check` que compara um `DateTime` com um literal agora gera outra expressão. Uma tabela que já
  existe mantém a antiga até você substituí-la, com um bloco `sql` de uma migration.

## LocalDateTime

Um `LocalDateTime` é **o que um relógio na parede mostra**, sem fuso: um compromisso às 09:00 continua às 09:00, onde
quer que seja lido. Em C#, é um `System.DateTime`.

```goql
entity Appointment {
  id: Uuid @primary
  starts: LocalDateTime @min("2000-01-01T00:00:00")
  cancelled: LocalDateTime?
}
```

| | `DateTime` | `LocalDateTime` |
| --- | --- | --- |
| Significa | Um instante | Uma data e hora sem fuso |
| Coluna no PostgreSQL | `timestamptz` | `timestamp without time zone` |
| Coluna no SQLite | `TEXT`, em UTC | `TEXT`, como escrito |
| `Kind` para escrever | `Utc` ou `Local` | `Unspecified` |
| `Kind` lido de volta | `Utc` | `Unspecified` |
| `now()` | Sim | Não (`ORM049` atribuído, `ORM048` comparado) |
| Literal | `"2024-01-31T13:45:00Z"` (`ORM046`) | `"2024-01-31T13:45:00"` (`ORM050`) |

- **Escrita.** Um valor `Utc` ou `Local` lança `ArgumentException` antes de qualquer coisa ser enviada, já que gravá-lo
  descartaria o fuso dele. Converta-o para o fuso que você quer dizer e então use
  `DateTime.SpecifyKind(value, DateTimeKind.Unspecified)`. `new DateTime(2024, 1, 31, 9, 0, 0)` já é `Unspecified`.
- **Misturar** os dois tipos em um filtro, uma atribuição ou um `check` é um erro de build (`ORM048`; `ORM044` através
  de um binding `with`).
- **Conversão.** `s.sold_at in zone "America/Sao_Paulo"` lê um `DateTime` como o `LocalDateTime` de um lugar, e [os
  membros dele](queries.md#o-dia-de-um-instante) são `date`, `time`, `year`, `month`, `day` e `hour`. O fuso é um nome
  da IANA: um offset ou uma abreviação são recusados. O caminho de volta é
  [`datetime(v.at.date, v.at.time, tz)`](queries.md#o-instante-de-uma-data-e-de-uma-hora).
- **Precisão.** Microssegundos, como em `DateTime`. No SQLite, o texto é `yyyy-MM-dd HH:mm:ss.ffffff`, então ele se
  ordena pelo tempo.
- **Mudar** um membro de um tipo para o outro é uma mudança que o `migration create` deixa para você, como um `declare`
  com um `todo`. Os valores não são convertidos para você: só a aplicação sabe em que fuso eles estão.

## Decimal

Um `Decimal` é comparado, ordenado e único pelo valor numérico nos dois bancos, com todos os dígitos de `decimal`.

- **Armazenamento.** `numeric` no PostgreSQL; `TEXT` no SQLite, porque o SQLite não tem um tipo decimal exato.
- **A collation no SQLite.** O Goodb compara esse texto com uma collation própria, `goodb_decimal`, que ele registra em
  toda conexão que abre. A coluna é declarada com ela, e todo filtro e `order by` sobre um `Decimal` a cita. A
  comparação é várias vezes mais lenta que sobre um inteiro; um índice (de `primary` ou `unique`) atende filtros de
  igualdade e de intervalo.
- **Literais** são lidos como `decimal`, nunca como `double`. Um literal que `decimal` não comporta é um erro de build:
  `ORM047` em um `check` ou em uma atribuição, `ORM065` em `where`.
- **Outras ferramentas** podem abrir o arquivo e ler as linhas, mas não conseguem avaliar uma expressão, um índice ou
  uma constraint que cite a collation: um `where` ou `order by` sobre a coluna, e uma escrita em uma tabela que tem um
  índice ou um check sobre ela, falham com `no such collation sequence: goodb_decimal`.
- **Um valor calculado além do que um `decimal` comporta**, em tamanho ou em dígitos, é comparado e ordenado pelo número
  dele. Versões anteriores o ordenavam como texto; um banco que indexou um valor assim precisa de
  `REINDEX goodb_decimal`.
- **Um texto que não é um número**, escrito por outra ferramenta, é ordenado depois de todos os números, pelos bytes
  dele. Ler uma linha assim falha.
- **Tabelas criadas por versões anteriores** têm a coluna sem a collation. Os filtros e o `order by` são numéricos mesmo
  assim, porque a citam, mas essas tabelas mantêm os índices e as constraints antigos, que comparam texto: um filtro não
  consegue usar o índice, um `check` com um limite pode aceitar ou rejeitar os valores errados, e `1` e `1.0` podem ser
  tratados como diferentes pelo `unique` se outra ferramenta os escreveu. O `EnsureCreated` não altera uma tabela que
  existe. Para ter a definição nova, crie a tabela de novo e copie as linhas dela, com a collation registrada na conexão
  que faz isso.

## JSON

Dois tipos guardam um documento JSON. Os dois são `string` em C#, e os dois aceitam qualquer documento válido:

| | `Json` | `JsonText` |
| --- | --- | --- |
| Coluna no PostgreSQL | `jsonb` | `json` |
| Coluna no SQLite | `TEXT` | `TEXT` |
| Devolve o texto exato | Só no SQLite: o PostgreSQL reordena chaves e descarta espaços e chaves repetidas | Sim |
| `==` e `!=` em filtros | Sim | Não (`ORM041`) |
| `unique`, `one_of`, `check` com `==` ou `!=` | Sim | Não (`ORM030`) |
| Ordenação, `<`, `>` (`ORM041`), `primary`, `concurrency` (`ORM030`) | Não | Não |

Use `Json`, a menos que o próprio texto importe, como em um payload assinado ou um registro de auditoria. No SQLite,
`==` compara o texto de um `Json`, então o mesmo documento com as chaves em outra ordem é diferente.

### Lendo valores dentro de um `Json`

Uma `query` ou `mutation` lê um campo dentro de um documento `Json` citando as chaves de objeto entre colchetes e
declarando o tipo esperado com `as`:

```goql
entity Event {
  id: Uuid @primary
  payload: Json
}

query high_value_events(city: String, minimum: Decimal) {
  from e in Event
  let total = e.payload["totals"]["gross"] as Decimal
  where e.payload["customer"]["city"] as String == city && total >= minimum
  order by total descending
  select {
    id = e.id
    city = e.payload["customer"]["city"] as String
    total = total
    label = e.payload["label"] as String ?? "unlabeled"
  }
}
```

- **Tipos suportados:** `String`, `Bool`, `Byte`, `Short`, `Int`, `Long`, `Float`, `Double` e `Decimal`. Qualquer outro
  tipo é um erro de build (`ORM671`), e omitir `as Type` é `ORM670`.
- **Sempre opcional:** o resultado é `Type?`, então ele funciona em comparações, joins, `let`, `??`, `is null` /
  `is not null`, `order by`, `distinct`, records de `into` com um membro opcional, e em `where` ou valores atribuídos de
  mutations. Também funciona através de uma referência (`o.event.payload["city"] as String`) e sobre um `let` que guarda
  um `Json`.
- **Sem falhas e sem coerção:** o banco nunca lança um erro por causa do que um documento contém. Ele retorna `null`
  quando a coluna é `NULL` no SQL, quando uma chave está ausente, quando algum passo do caminho não é um objeto JSON
  (inclusive arrays: `["0"]` lê a chave de objeto `"0"`, nunca uma posição de array), quando o valor é o `null` do JSON,
  quando o valor tem outro tipo JSON (`"12"` como `Int`, `12` como `String` ou `true` como número são todos `null`), ou
  quando o tipo de destino não comporta o número (como `1.5` como `Int`, overflow, underflow, ou um número cuja precisão
  ou escala excede `Decimal`).
- **PostgreSQL e SQLite coincidem:** os dois bancos retornam a mesma resposta para chaves de objeto com aspas, pontos,
  `$`, colchetes, espaços, caracteres fora do ASCII, chaves vazias (`[""]`), chaves com aparência de número (`["0"]`),
  chaves duplicadas (a última vence), notação científica (`1e2` como `Int` é `100`) e dígitos exatos de `Decimal`.
- **Onde é recusado:**
  - `JsonText` não pode ser lido por chave (`ORM673`); declare o membro como `Json`.
  - Regras de schema e migrations — `check`, `postgres::policy`, `index`, `unique`, `@default` e migrations `.goml` —
    não permitem ler dentro de um `Json` (`ORM674`).
  - Um `Json` inteiro não é lido como outro tipo: `as Type` vem depois de uma chave (`ORM675`). Fora de um `Json`, `as`
    é um [cast](queries.md#casts).
- **Fora desta versão:**
  - Posições de array (`[0]`) e chaves dinâmicas vindas de parâmetros (`[key]`) (`ORM672`).
  - `Uuid`, `DateTime`, `LocalDateTime`, `Date`, `Time`, `Char`, `Bytes` ou scalars próprios como destino de `as`
    (`ORM671`).
  - Extrair um objeto ou array aninhado com `as Json` (`ORM671`).
  - Escrever uma chave dentro de um documento `Json` (`e.payload["city"] = city`, `ORM676`); atribua o membro `Json`
    inteiro.
  - Índices de expressão sobre uma chave JSON.

## Bytes

`Bytes` é conteúdo binário, como um arquivo, um digest ou uma chave de uma cifra: `bytea` no PostgreSQL e `BLOB` no
SQLite.

```goql
entity Attachment {
  id: Uuid @primary
  content: Bytes @max_length(1048576)
  digest: Bytes @unique
  preview: Bytes?
}
```

- `==` e `!=` comparam o conteúdo no banco, e `x in list` recebe um parâmetro `List<Bytes>`. `length(a.content)`
  conta bytes, também em um `@check`; `@max_length`, `@min_length` e `@length` os limitam.
- Um valor vazio não é um valor ausente.
- Não há literal, portanto não há `@default`: passe um parâmetro. Para uma coluna `Bytes` obrigatória, o
  `migration create` escreve três passos: a coluna como opcional, um `todo` a ser substituído pelo SQL que a preenche, e
  a coluna como obrigatória.
- Nada o ordena (`order by`, `<`, `min`, `max`), e ele não é `@primary` nem `@concurrency`, nem a `key:` de uma coleção,
  nem elemento de uma [coleção de valores](references-and-collections.md#coleções-de-valores). O C# compara um `byte[]`
  por referência, então uma busca por ele em memória falharia. `@unique` funciona.
- **Os records gerados comparam referências.** Dois resultados com os mesmos bytes não são `Equals`; compare-os com
  `SequenceEqual`, ou dê a um `scalar` sobre `Bytes` um [tipo
  seu](custom-types-and-database-features.md#tipos-próprios-em-c) que compare pelo conteúdo.
- Em uma coleção de um shape, o SQLite envia as linhas como JSON, que não comporta bytes: cada valor trafega como um
  texto hexadecimal com o dobro do tamanho e é decodificado enquanto é lido. O PostgreSQL envia um array de `bytea`.

## Valores atribuídos

O que uma mutation atribui a um membro é conferido quando o projeto passa pelo build, e um literal é transformado em um
valor C# do tipo do membro, então os dois bancos recebem a mesma coisa:

| Membro | Literal |
| --- | --- |
| `String` | `"text"` |
| `Char` | `"x"`, um caractere |
| `Byte`, `Short`, `Int`, `Long` | `42` ou `-42`, dentro do intervalo do tipo |
| `Float`, `Double` | `1.5` ou `-1.5` |
| `Decimal` | `1.5` ou `-1.5`, entre aspas ou não |
| `Uuid` | `"0f8fad5b-d9cb-469f-a165-70867728950e"` |
| `DateTime` | `"2024-01-31T13:45:00Z"`, com o offset |
| `LocalDateTime` | `"2024-01-31T13:45:00"`, sem offset |
| `Date` | `"2024-01-31"` |
| `Time` | `"13:45:00"`, cortado no microssegundo |
| `Bool` | `true` ou `false` |
| `Json`, `JsonText` | Um documento JSON entre aspas, com `\"` antes de cada uma das aspas dele: `"{\"name\": \"Ada\"}"`. Um `Json` não aceita `\u0000`, nem metade de um par substituto, nem um número com mais de 131072 dígitos antes do ponto ou 16383 depois dele. Em um schema, só `\"` é um escape do GoodbQL, então os escapes do JSON são escritos uma vez, como `\n`, e uma aspa dentro de uma das strings dele como `\u0022` |

Um literal de uma constraint também tem o tipo do membro dela. Um limite `Date` ou `Time`, em `min`, `max`, `range`, nas
formas exclusivas deles, em `one_of` ou `check`, é escrito entre aspas e chega ao DDL como uma data ou uma hora. Um
limite de `min`, `max`, `range` ou das formas exclusivas deles sobre um `Float` ou um `Double` é um número dentro do
intervalo do tipo.

Limites e valores permitidos podem ser negativos (`@range(-5, 5)`) e podem ter um expoente (`@max(1.5e-3)`), que nenhuma
query ou mutation aceita. Um membro numérico aceita números sem aspas, um `String` ou um `Char` aceita texto entre
aspas, um `Bool` aceita `true` ou `false`, e qualquer outra coisa é `ORM058`. Uma constraint com mais ou menos
argumentos do que aceita, ou com um comprimento que não é um número inteiro, é `ORM118`. Um valor de `one_of` é um valor
que o membro consegue guardar, então uma fração, um expoente ou um número fora do intervalo em um membro inteiro, e um
texto de mais de um caractere em um `Char`, são `ORM058`, como em um `check` com `in`; um limite só é usado em
comparações, e `@max(2.5)` em um `Int` é aceito. No bloco `rules` de uma entidade, as constraints são `check`, além de
`unique` e `primary` com os nomes dos membros; qualquer outra constraint ali é `ORM036`. Uma constraint de um membro
trata só daquele membro, então um `@unique` ou um `@primary` que cita membros ali também é `ORM036`.

Uma unit que escreve um valor que o `one_of` não lista, ou compara um membro com um deles por `==`, `!=` ou `in`, é um
erro de build (`ORM425`): o valor nunca é gravado, então nunca é encontrado. Isso olha para os valores escritos na unit,
não para os parâmetros, nem para uma coluna de outro [tipo](custom-types-and-database-features.md#tipos-de-coluna), que
pode comparar de outro jeito. `<` e `>` aceitam qualquer valor do tipo, assim como aquilo a que uma comparação recorre
por `??` ou `? :`, como em `u.role == (role ?? "")`, que pode ter a intenção de não encontrar nenhuma linha. Aquilo a
que uma atribuição recorre é gravado, então precisa estar listado. Um membro de uma `external entity` fica de fora, já
que as constraints da tabela dela não são exigidas, assim como um de um trait que uma entidade assim estende. Em um
banco que foi assumido sem a constraint, linhas podem conter outro valor: passe-o como parâmetro para encontrá-las.

Uma comparação em um `check` segue a mesma regra: um membro é comparado com um literal do tipo dele (`n > "5"` sobre um
`Int` é `ORM058`), e com um membro cujo tipo é comparável nos dois bancos, que é o próprio tipo dele, outro número para
um número (mas não um `Decimal` com um `Float` ou um `Double`), e `String` com `Char`. Um `Bool` é escrito como
`@check(done)` ou `@check(!done)`. Um `check` aninha e encadeia só até onde qualquer [expressão](queries.md#predicados)
vai.

## Nomes para tipos e membros compartilhados

| | O que é | Tem regras | |
| --- | --- | --- | --- |
| `alias` | outro nome para um tipo, inclusive uma coleção | não | `alias Titles = Map<String, Title>` |
| `scalar` | um valor com constraints | sim | `scalar Locale extending String @max_length(5)` |
| `trait` | membros que entidades reutilizam | as dos membros | `trait Audited { created_at: DateTime }` |
| `abstract entity` | uma entidade da qual outras herdam, uma tabela para cada entidade concreta | as dos membros | `abstract entity Party { … }` |

Um **alias** desaparece depois que o build o lê: o C#, o SQL e as migrations são os do tipo que ele nomeia. Ele pode
nomear um tipo de valor, um `scalar`, uma entidade, uma coleção com os argumentos de tipo dela ou outro alias, pode ser
declarado depois do uso e em qualquer arquivo do módulo dele, e serve para membros, coleções, a base de um scalar,
`extending`, parâmetros e a entidade de uma unit. Não aceita annotation (um tipo com regras é um `scalar`) nem `?`, que
fica onde um membro é declarado. Um alias de nada é `ORM320`, um de si mesmo é `ORM321`, um opcional é `ORM322`, e um
nome que outra coisa já tem é `ORM323`.

```goql
alias Money = Decimal

entity Invoice {
  id: Uuid @primary
  total: Money
  discount: Money?
}
```

Um **scalar** é um tipo com nome próprio e regras que todo membro dele recebe:

```goql
scalar Locale extending String @max_length(5)

entity Title {
  id: Uuid @primary
  locale: Locale
}
```

Uma unit também declara um parâmetro com o nome de um scalar (`locale: Locale`, `locale: Locale? = null`,
`locales: List<Locale>`), do tipo C# da base dele, ou de [um tipo
seu](custom-types-and-database-features.md#tipos-próprios-em-c). Um parâmetro não confere nenhuma constraint do scalar:
o banco confere o que é escrito, e um valor que nenhuma linha pode conter não encontra nenhuma. Todo arquivo de um
módulo que declara um scalar lhe dá a mesma base; duas bases são `ORM660`, em cada declaração (`ORM397` onde uma tem
`@csharp`). Um parâmetro `Set`, `Bag` ou `Map` aceita apenas os tipos de valor, não um scalar. Um scalar não tem o nome
de um tipo da linguagem nem o de uma entidade do próprio módulo (`ORM323`), e uma entidade ou um trait também não tem o
nome de um tipo de valor (`ORM413` para um `record`).

Um **trait** é um conjunto de membros que entidades, entidades abstratas e outros traits recebem com `extending`,
quantos quiserem. Ele não tem tabela nem tipo ou interface em C#, não é consultado e não é tipo de um membro (`ORM324`).
Aceita o mesmo que uma `abstract entity` aceita, inclusive um bloco `rules`, e é declarado antes de quem o estende, no
mesmo arquivo. Um trait alcançado por dois caminhos conta uma vez; dois membros com o mesmo nome vindos de dois lugares
são `ORM034`; um trait estende apenas traits.

```goql
trait Audited {
  created_at: DateTime
  updated_at: DateTime?
}

abstract entity Party {
  id: Uuid @primary
  name: String
}

entity Person extending Party, Audited {
  birth: Date
}
```

Uma **abstract entity** diz que cada entidade que a estende *é* um exemplar dela, com uma tabela própria para cada uma:

```goql
abstract entity Party {
  id: Uuid @primary
  name: String
}

entity Company extending Party {
  tax_number: String
}
```

## Tabelas que o build recusa

| Código | Caso |
| --- | --- |
| `ORM030` | Um token de concorrência que não é um número |
| `ORM155` | `@generated` em qualquer coisa que não seja um membro `Short`, `Int` ou `Long` que sozinho é a chave primária |
| `ORM156` | `@default` em um membro `@generated` ou `@concurrency`, em uma chave (a não ser o de um valor de sessão em uma chave de vários membros), ou `now()` em um membro que não é `DateTime`. Um valor que o membro não consegue guardar é `ORM058` |
| `ORM157` | `@concurrency` em um membro opcional ou em um membro da chave |
| `ORM032` | Duas tabelas, constraints ou índices que teriam o mesmo nome no banco, em um arquivo ou em dois. Toda constraint conta nos nomes da tabela dela; tabelas, `unique` e `primary` contam também nos do schema. Os nomes são comparados como o PostgreSQL os corta (63 bytes) e sem considerar maiúsculas e minúsculas, e os schemas de forma exata, que são os que `@schema("…")` e `@table("…", schema: "…")` dão. O SQLite não tem schemas, então o nome de um índice precisa ser o único entre as tabelas e os índices de todos os módulos, também em um projeto só de PostgreSQL; ele não nomeia nenhuma constraint em um schema, e não exige mais nada de uma. Duas referências cujas chaves estão sobre as mesmas colunas e apontam para coisas diferentes derivam um mesmo nome de chave estrangeira, que o PostgreSQL recusa e o SQLite aceita: isso é relatado, a menos que `GoodbDatabases` seja só `Sqlite`. O mesmo vale para duas referências que são a mesma chave estrangeira duas vezes, com o mesmo alvo, a mesma chave dele e as mesmas colunas: remova uma, ou dê a cada uma as próprias colunas |
| `ORM036` | Mais de uma chave primária (vários membros são uma chave só com `primary(a, b)` em `rules`), um membro opcional em uma chave, uma referência que é o único membro de uma chave (a mensagem diz que membros declarar e compartilhar com ela), um membro citado duas vezes, uma quebra de linha em um nome no banco, ou um [`postgres::no_overlap`](#períodos-que-não-se-sobrepõem) sem `check(starts < ends)`, sem `btree_gist`, com `includes_end: true` sobre membros que não são `Date`, ou em um projeto com SQLite |
| `ORM013` | Uma entidade declarada duas vezes em um módulo, ou duas entidades que seriam a mesma tabela |
| `ORM131` | Duas entidades de um módulo cujos nomes diferem só em maiúsculas e minúsculas, mesmo com dois nomes de tabela |
| `ORM133` | Uma entidade sem nenhum valor e sem nenhuma referência para uma entidade |

Um `Time` é mantido até o microssegundo nos dois bancos, parâmetros incluídos: a sétima casa decimal de um `TimeOnly` é
descartada.

Um literal `Date` ou `Time` em `one_of` ou `check`, e um limite no primeiro ou no último valor de um tipo, agora são
escritos de forma diferente no DDL. Uma tabela que já existe mantém a constraint antiga até você substituí-la, com um
bloco `sql` de uma migration.

Um literal `Uuid` em uma constraint também é conferido, e escrito na forma em que o SQLite guarda uma chave (em
maiúsculas), que é como um parâmetro `Guid` é vinculado. Uma constraint que já tinha um permanece até você substituí-la.
No SQLite, uma chave que outra ferramenta gravou em minúsculas continua sendo outro texto.

`now()` é um instante: ele vai para um `DateTime` ou, atribuído sozinho, para um `String`, como o texto que cada
banco escreve. As units também [o comparam e calculam com ele](queries.md#now). Em qualquer outro membro, `Date` e
`Time` incluídos, é um erro de build (`ORM058`; `ORM049` para um `LocalDateTime`).

Uma referência aceita os literais da chave para a qual aponta, e um scalar próprio os do tipo base dele.

Um parâmetro tem o tipo do membro. A única exceção é um número mais estreito da mesma família, que não perde nada:
`Byte`, `Short` e `Int` vão para os inteiros maiores, e `Float` para `Double`. Qualquer outra coisa é `ORM058`.
