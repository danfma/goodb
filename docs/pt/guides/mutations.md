# Mutations

Escrita de dados com `mutation`: `insert`, `update`, `delete`, valores ausentes, membros preenchidos pelo schema, `returning`, upserts (`matched by … else`), parâmetros record, inserts de listas em massa, blocos `atomic` e bindings `with`.

## Mutation

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String;
  created_at: DateTime;
}
-->

<!-- example:define post goql
entity Post {
  id: Uuid @primary;
  title: String;
  status: String;
  author: User;
}
-->

<!-- example:uses user -->
```goql
mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

Mutations suportam `insert`, `update` e `delete`. A atribuição usa um único `=` dentro dos corpos de insert e set.

O lado direito pode ser calculado. Em `set`, ele pode ler membros da linha que está sendo alterada (não através de uma referência), e `+=` e `-=` somam e subtraem do valor armazenado:

<!-- example:goql
entity Product {
  id: Uuid @primary;
  stock: Int;
  sold: Int;
}
-->
```goql
mutation take_stock(id: Uuid, n: Int) {
  update Product p
  where p.id == id && p.stock >= n
  set {
    p.stock -= n
    p.sold = p.sold + n
  }
}
```

O cálculo acontece no banco de dados, então nenhuma leitura vem antes e comandos concorrentes não perdem as alterações uns dos outros. Um valor calculado precisa converter implicitamente para o membro, como no C#, e não pode ser um valor que possa faltar quando o membro é obrigatório. `+=` também concatena texto. Um valor armazenado ausente continua ausente. Um `insert` não tem linha armazenada, por isso aceita apenas cálculos sobre parâmetros e literais.

O `where` de um `update` ou `delete` aceita os mesmos predicados de uma query, inclusive referências:

<!-- example:uses user, post -->
```goql
mutation archive_posts_of(email: String) {
  update Post p
  where p.author.email == email && p.status != "archived"
  set { p.status = "archived" }
}
```

### Linhas com outras, e sem outras

O `where` de um `update` e de um `delete` aceita `any` e `all` sobre uma query, com o significado que eles têm em uma
query:

<!-- example:goql
entity Batch {
  id: Uuid @primary;
  owner_id: Uuid;
  status: String;
  digest: Digest?;
}
entity BatchItem {
  id: Uuid @primary;
  batch: Batch;
}
entity Digest {
  id: Uuid @primary;
  status: String;
}
-->
```goql
mutation cancel_empty(owner_id: Uuid) {
  update Batch b
  where b.owner_id == owner_id
    && !any(from item in BatchItem where item.batch.id == b.id)
  set { b.status = "Cancelled" }
}

mutation delete_unsent(owner_id: Uuid) {
  delete Batch b
  where b.owner_id == owner_id
    && (b.digest is null || any(from g in Digest where g.id == b.digest.id && g.status == "Open"))
}
```

É uma instrução só, com um `EXISTS` para cada query, e dá o número de linhas que gravou. `all` de nenhuma linha é
verdadeiro, então `all(from item in BatchItem where item.batch.id == b.id select …)` também pega os batches sem itens.

- **O que a query enxerga.** As policies e os valores de sessão das tabelas que ela lê valem nela, como em qualquer query.
  Ela pode ler a tabela que é gravada, com outro nome, e nos dois bancos enxerga as linhas como estavam antes da
  instrução: um `delete` das linhas que têm uma igual apaga as duas.
- **Sem `when` dentro dela** (`ORM612`), e portanto sem `or where`: escreva `||`. Um filtro que é deixado de fora
  gravaria mais linhas.
- Só `any(from …)` e `all(from …)`. Uma coleção pelo nome (`any(b.items)`), `count` e as outras agregações ali, e qualquer
  uma delas em um `insert` ou em um `if`, são `ORM612`. O `set` de um `update` [aceita todas elas](#um-valor-de-outras-linhas).
  Dentro da query, tudo o que uma query entre parênteses aceita é aceito, menos `when`.
- Com `order by` e `take` de um `update`, as linhas são escolhidas entre as que passam pelo `where` inteiro.

**Outra transação pode acrescentar um item nesse meio tempo.** No PostgreSQL, uma que faz commit entre o que o `any` lê e
o fim da sua transação não é vista, e um batch com um item é cancelado. Onde isso importa, faça uma destas coisas:

- Bloqueie o pai primeiro. Em uma transação, leia os batches com `lock b to delete`, e então execute a mutation. Um insert de um
  item que se refere a um batch bloqueado espera o fim da sua transação. O lock precisa ser `to delete`: os mais fracos
  deixam esse insert passar.
- Deixe uma constraint decidir. Para um `delete`, a chave estrangeira do item se recusa a deixá-lo sem o batch, a menos que
  ela tenha `@when_deleted(delete)`, que apaga o item novo também.

O SQLite tem um escritor por vez, então nada é gravado entre os dois.

### Um valor de outras linhas

O `set` de um `update` aceita uma agregação sobre uma query: `count`, `any`, `all`, `sum`, `average`, `min` ou `max`, sozinha ou
em um valor maior. Ela dá um valor para cada linha que é atualizada, e pode ler os membros dessa linha:

<!-- example:goql
entity Case {
  id: Uuid @primary;
  owner_id: Uuid;
  entries: Int;
  closed_at: DateTime?;
}
entity Entry {
  id: Uuid @primary;
  case: Case;
  recorded_at: DateTime;
}
-->
```goql
mutation close_case(id: Uuid) {
  update Case c
  where c.id == id
  set { c.closed_at = max(from e in Entry where e.case.id == c.id select e.recorded_at) }
}

mutation count_entries(owner_id: Uuid) {
  update Case c
  where c.owner_id == owner_id
  set { c.entries = count(from e in Entry where e.case.id == c.id) }
}
```

- **O que pode faltar.** `min`, `max` e `average` de nenhuma linha são null, então um membro obrigatório os recusa: dê um valor
  com `??`, como em `max(from … select e.recorded_at) ?? now()`. `count` e `sum` de nenhuma linha são 0.
- **O que a query enxerga** é o que [enxerga](#linhas-com-outras-e-sem-outras) uma no `where`: as policies valem, e as linhas
  são as de antes da instrução, nos dois bancos, também onde ela lê a tabela que é gravada.
- **Outra transação pode alterar uma entrada nesse meio tempo**, e o valor gravado não a considera. Em uma transação, leia antes
  o caso com `lock c to delete`, o que segura entradas novas que se referem a ele. Onde as entradas também mudam, ou são apagadas,
  leia-as com `lock e to update` também. Nenhuma chave estrangeira ajuda aqui. O SQLite tem um escritor por vez.
- `+=`, `-=` e `??=` também aceitam uma, assim como um `update` com `order by` e `take`, para as linhas que ele escolheu.
- **Só em `set`, e só sobre uma query.** `update … matched by`, `else update` e `insert` não aceitam nenhuma. Também não há coleção
  pelo nome (`count(c.entries)`; escreva `count(from e in c.entries)`) nem `when` dentro da query: tudo isso é `ORM612`.
- Um item de um `Set`, `List`, `Bag` ou `Map` é um parâmetro, um literal ou um binding de `with`, então não aceita nenhuma
  (`ORM065`). A query não parte de uma coleção atrás de uma referência (`from e in c.owner.entries`): escreva a entidade, com
  um `where`.

Nenhum parâmetro de uma mutation tem default (`ORM062`): um argumento esquecido ampliaria as linhas que ela altera, ou gravaria um valor que ninguém informou.

Uma escrita que um banco de dados recusaria é um erro de build: um bloco `insert` ou `set` vazio (`ORM059`), um membro atribuído duas vezes (`ORM028`), uma função da biblioteca padrão que não seja `now()` (`ORM065`, onde quer que esteja escrita) e um `insert` que omite um membro ou uma referência obrigatória (`ORM026`). Obrigatório significa não marcado com `?` e não preenchido pelo schema. O build só conhece o que o schema declara, então escreva nele o que um banco já existente preenche: `@generated` para uma chave, `@default` para um valor.

## Atribuindo só o que está faltando

`??=` grava um valor onde nenhum está armazenado, e mantém o que já existe:

<!-- example:goql
entity Lease {
  id: Uuid @primary;
  touched_at: DateTime?;
  note: String?;
}
-->
```goql
mutation touch_lease(id: Uuid, note: String?) {
  update Lease l where l.id == id
  set { l.touched_at ??= now(); l.note ??= note ?? "none" }
}
```

`a.x ??= b` é `a.x = a.x ?? b`, com as mesmas regras, tipos e SQL; `b` é tudo o que vem depois, incluindo um `? :`. Ele vai em `set`, em `else update` (e `update … matched by`) e nas instruções de dados de migrations, e não em um `insert` nem em um `overwrite`. O membro à esquerda pode estar ausente, ou é um `String`. Uma referência, um item de um `Map` e uma coleção não o aceitam, e `??= null` é recusado.

- A linha conta como atualizada, e o membro `@concurrency` dela é contado, mesmo que cada valor já estivesse lá.
- Em um upsert, o lado esquerdo é a linha armazenada, e não a que o `insert` propõe.
- É uma única instrução, então duas que rodam ao mesmo tempo não sobrescrevem uma à outra.

## Gravando um valor ausente

Um parâmetro escrito como `name: Type?` pode não ter valor, e `null` é esse valor onde um é atribuído:

<!-- example:goql
entity Membership {
  id: Uuid @primary;
  valid_to: Date?;
}
-->
```goql
mutation end_membership(id: Uuid, last_day: Date?) {
  update Membership m where m.id == id
  set { m.valid_to = last_day }
}

mutation reopen(id: Uuid) {
  update Membership m where m.id == id
  set { m.valid_to = null }
}
```

O parâmetro em C# é `DateOnly?`, `string?` e assim por diante, sem default: o chamador sempre o informa. Ele aceita um tipo de valor ou a chave de uma entidade (`seat: Seat?` é um `SeatKey?`), e nenhum `List`, `Set`, `Bag` ou `Map` (`ORM333`). Um default, como em `last_day: Date? = null`, é só para uma query (`ORM062`).

`null` também é um ramo de um `? :`, no valor atribuído como [onde quer que um valor seja calculado](queries.md#escolhas), inclusive aninhados. O tipo dele é o do membro e do outro ramo:

<!-- example:goql
entity Account {
  id: Uuid @primary;
  locked_until: DateTime?;
}
-->
```goql
mutation lock(id: Uuid, keep: Bool, until: DateTime) {
  update Account a where a.id == id
  set { a.locked_until = keep ? until : null }
}
```

Os dois ramos `null` são recusados, e um membro obrigatório recusa um valor desses assim como recusa `null` (`ORM065`). Sozinho em uma condição, uma comparação ou uma seleção, ou ao lado de outro operador (`??`, `+`), `null` é `ORM001`. Uma referência a uma chave composta recebe uma chave inteira, o que um `? :` não é.

`null` é escrito em `insert`, `set`, `overwrite`, `else update` e em uma instrução de dados de uma migration. Ele vai, assim como um parâmetro `Type?`, para um membro opcional ou uma referência opcional, em todas as colunas próprias no caso de uma composta; um membro que uma referência compartilha não é gravado. Atribuir qualquer um dos dois a um membro obrigatório é um erro de build (`ORM065`); uma coleção de valores é sempre obrigatória, e não guarda nada como uma coleção vazia. Um membro `@default` é gravado como ausente, e não com o default: só omiti-lo dá o default.

Um parâmetro `Type?` é usado como um membro opcional: à esquerda de `??`, em aritmética e texto, em um valor selecionado, como argumento de uma [função](advanced-units.md#funções-do-banco-de-dados) que aceita um valor ausente e em `is null` e `is not null`. Enquanto ele puder estar ausente, não é comparado nem pesquisado (`==`, `<`, `in`, `like`, `contains`, a chave de `map[key]`), não é uma condição por si só, e `skip` e `take` não o aceitam (`ORM065`). Ele é lido como presente [onde uma condição pergunta antes](queries.md#onde-uma-condição-pergunta-antes), como em `owner is not null && r.owner == owner`. Um filtro de uma query é deixado de fora quando não há valor com [`when`](queries.md#filtros-opcionais).

### O que o `where` de um `update` mostrou

Uma linha que é gravada passou pelo `where`. Então o que ele mostra com `is not null`, sozinho ou unido por `&&`, está lá no `set` e
no `returning`, e vai para um membro obrigatório sem um `??`:

<!-- example:goql
entity Order {
  id: Int @primary;
  total: Decimal;
  label: String;
  nick: String?;
}
-->
```goql
mutation lower_total(id: Int, by: Decimal?) {
  update Order o where o.id <= id && by is not null && o.total < by
  set { o.total = by }
  returning o.id
}

mutation take_nick() {
  update Order o where o.nick is not null
  set { o.label = o.nick; o.nick = null }
  returning { o.id; o.nick }
}
```

- Um **parâmetro** está lá nos dois. `where o.id == id && by is not null` é aceito onde só o `set` lê `by`; `where by is not null` sozinho,
  que não escolhe nenhuma linha, continua sendo `ORM071`.
- Um **membro** da linha, ou uma referência, está lá nos valores do `set`, que leem a linha como ela era. No `returning` ele está lá só se
  o `set` não o grava, nem uma coluna que ele compartilha: `o.nick` acima é `string?`, e seria `string` sem `o.nick = null`.
- Nada sob `||` ou `!` conta, nem outra comparação, como `o.nick != ""`.
- Vale para um `update … take` e para um que um `with` guarda, e não para um `delete`, para `update … matched by` nem para um item que é posto em uma
  coleção ou tirado dela. `returning o` dá a entidade, cujos membros mantêm os tipos.
- Um trigger seu que tira o valor de novo não é visto, e a leitura então falha. Nesse caso, leia o membro em uma query.

## Valores que o schema preenche

<!-- example:name order_entity -->
```goql
entity Order {
  id: Long @primary @generated
  created_at: DateTime @default(now())
  status: String @default("open")
  version: Int @concurrency
  total: Decimal
}
```

| Membro | Quem grava | Um comando pode atribuí-lo? |
| --- | --- | --- |
| `@generated` | O banco de dados, no insert | Só com `overwrite`, em um `insert` |
| `@default(value)` | O Goodb, no SQL de um `insert` que o omite | Sim, com uma atribuição simples |
| `@concurrency` | O Goodb: 0 no insert, `+ 1` em cada `update` | Só com `overwrite`, em um `insert`; é lido e comparado em qualquer lugar |
| [o `index` de uma `List`](references-and-collections.md#list-com-um-index) | A instrução de um `insert` que o omite: a próxima posição do dono | Sim, com uma atribuição simples |

Um `@default(session.name)` é um default desses, também em um membro de uma [chave de vários membros](multi-tenancy.md#o-tenant-na-chave): o `insert` continua retornando a chave inteira.

<!-- example:uses order_entity -->
```goql
mutation place_order(total: Decimal) {
  insert Order o { o.total = total }
  returning o
}
```

`returning` e um binding `with` dão o que foi preenchido. A documentação XML do método gerado cita o que o comando não gravou: "Filled by the database: `id`. Filled by the schema: `created_at` = now, `status` = "open", `version` = 0."

- Um `insert` atribui pelo menos um membro, mesmo quando o schema poderia preencher todos (`ORM059`).
- Um default vale para um membro que é **omitido**. Um membro opcional que recebe um [valor ausente](#gravando-um-valor-ausente), `null` ou um parâmetro `Type?` sem valor, é armazenado como ausente.
- Todo [`now()`](queries.md#now) de uma instrução é o mesmo instante.
- Uma atribuição simples a um membro `@generated` ou `@concurrency` é `ORM158`.

### Sobrescrevendo um valor preenchido

Uma importação traz as chaves e as versões que as linhas já têm:

<!-- example:uses order_entity -->
```goql
mutation import_order(id: Long, total: Decimal, version: Int) {
  insert Order o {
    overwrite o.id = id
    overwrite o.version = version
    o.total = total
  }
}
```

`overwrite` é usado em um `insert`, sobre um membro `@generated` ou `@concurrency`, e em nenhum outro lugar (`ORM159`).

No PostgreSQL, uma chave que foi gravada **não** avança a sequence da coluna, então um insert posterior pode sortear a mesma chave e falhar com uma violação de unique (`23505`). Depois de uma importação, avance a sequence uma vez:

```sql
SELECT setval(pg_get_serial_sequence('"app"."order"', 'id'), (SELECT max("id") FROM "app"."order"));
```

O SQLite continua a partir da maior chave que já viu, e não precisa de nada.

## Returning

Sem `returning`, todo comando de escrita — `insert` simples, `update`, `delete`, `insert` de lista, `else discard`, `else update` e `else update … if` — retorna `ValueTask<int>`, o número de linhas gravadas (`1` para um `insert` simples, `1` ou `0` quando um conflito descarta ou uma condição recusa). O SQL dele não tem `RETURNING`, então o PostgreSQL não pede privilégio de `SELECT` a um `insert` simples (sem `else`) nem aplica nenhuma policy de `SELECT` à linha nova.

Para ler de volta uma chave `@generated` ou quaisquer colunas, escreva `returning`:

<!-- example:uses user -->
```goql
mutation create_user_id(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
  returning u.id
}
```

- `returning u` retorna a entidade.
- `returning u.id` retorna um escalar.
- `returning { u.id; u.email }` retorna uma projeção (pelo menos um membro; um `returning { }` vazio é `ORM001`).
- Ele aceita os membros da linha como são. Um valor calculado ou renomeado, como `returning u.visits + 1`, `returning lower(u.email)` ou `returning { u.id; n = u.visits - 1 }`, é `ORM001`: calcule-o em C#, ou em uma query que lê a linha.
- De uma referência, ele aceita o que a linha guarda, como um `select` faz sem join:
  - **`p.author`** é a chave da referência, como `UserKey`, ou `UserKey?` de uma opcional. Uma referência `by (code)` dá o tipo dessa chave.
  - **`p.author.id`** é um membro da chave, também um entre vários ou um que é `shared`. De uma referência opcional, ele é nullable.
  - **`p.author.email`** não está na linha: é `ORM065`. Leia-o em uma query.
  - Uma parte tem o nome que tem na outra entidade, então `{ p.id; p.author.id }` tem dois com o nome `Id` em C# e é `ORM028`, como em um `select`. `returning` não dá outro nome: retorne a referência, `{ p.id; p.author }`, e leia `Author.Id`.

<!-- example:uses user, post -->
```goql
mutation publish_post(id: Uuid) {
  update Post p
  where p.id == id
  set { p.status = "published" }
  returning one { p.title; p.author }
}

mutation drop_drafts() {
  delete Post p
  where p.status == "draft"
  returning p.author.id
}
```

```csharp
PublishPostResult? post = await session.PublishPost(id);   // post.Author is a UserKey
IReadOnlyList<Guid> authors = await session.DropDrafts();
```

Em um binding `with`, um `insert` sem `returning` ainda vincula a chave primária da linha gravada (`p.author = u`).

Um `update` ou um `delete` pode mudar várias linhas, uma ou nenhuma. Sem mais nada, `returning` dá **todas as linhas que mudaram**, em uma `IReadOnlyList<T>` que é vazia quando nenhuma correspondeu e cuja ordem não é prometida. `returning one` dá a linha ou `null`:

<!-- example:uses user -->
```goql
mutation change_email(id: Uuid, email: String) {
  update User u
  where u.id == id
  set { u.email = email }
  returning one u
}

mutation forget_users(before: DateTime) {
  delete User u
  where u.created_at < before
  returning u.id
}
```

```csharp
User? user = await session.ChangeEmail(id, "ada@example.org");
IReadOnlyList<Guid> forgotten = await session.ForgetUsers(limit);
```

- O build prova que `one` é uma linha no máximo, por uma chave ou por um `take 1`, como em uma query ([uma linha no máximo](queries.md#uma-linha-no-máximo-select-one)). Sem prova, é `ORM707`.
- `null` significa que nenhuma linha correspondeu. Não encontrar a linha é um resultado comum, então a chamada não falha e uma transação do chamador pode receber commit.
- `returning one u.nickname` de um membro opcional é um erro de build (`ORM150`), porque `null` não diria se a linha estava lá. Escreva `returning one { u.nickname }`.

Um `insert` e um `update … matched by` não aceitam `one` (`ORM708`): eles já dizem quantas linhas dão. Em um `else discard` e em um `else update … if` (sem `else keep`), a linha pode não estar lá, então o resultado também é nullable.

Um `insert` com `returning`, sem `else`, com `else keep` ou com um `else update` incondicional, sempre dá uma linha, por isso o resultado dele não é nullable.

## Upsert (`matched by … else`)

Uma escrita por chave parte de um de dois lados: um `insert` que pode encontrar uma linha, ou um `update` que pode não encontrar nenhuma. O comando diz o que é tentado, `matched by` diz como uma linha é reconhecida, e `else` o que acontece caso contrário:

<!-- example:goql
entity Page {
  id: Int @primary;
  path: String @unique;
  first_visit: DateTime;
  last_visit: DateTime;
  visits: Int;
}

entity Reading {
  id: Int @primary;
  seen_at: DateTime;
  value: Decimal;
}
-->
```goodbql
# An insert that may meet a row: count the visit and keep the first one.
mutation visit_page(id: Int, path: String, at: DateTime) {
  insert Page p matched by p.path {
    p.id = id
    p.path = path
    p.first_visit = at
    p.last_visit = at
    p.visits = 1
  } else update same except p.first_visit {
    p.visits += 1
  }
  returning p
}

# Only what is newer; otherwise the stored row comes back untouched.
mutation record_reading(id: Int, seen_at: DateTime, value: Decimal) {
  insert Reading r matched by r.id {
    r.id = id
    r.seen_at = seen_at
    r.value = value
  } else update same if r.seen_at <= seen_at
    else keep
  returning r
}

# An update that may meet none.
mutation touch_page(id: Int, path: String, at: DateTime) {
  update Page p matched by p.path == path {
    p.last_visit = at
    p.visits += 1
  } else insert same {
    p.id = id
    p.first_visit = at
    p.visits = 1
  }
  returning p
}
```

Os dois lados compilam para **uma única instrução** (`INSERT … ON CONFLICT … DO UPDATE` / `DO NOTHING`), atômica, em uma única ida ao banco — nunca um `update` seguido de um `insert` —, então duas sessões sobre a mesma chave não perdem as alterações uma da outra nem disputam entre instruções. Nada é lido antes da escrita.

Com uma segunda constraint `unique`, duas sessões que inserem a **mesma linha nova** ao mesmo tempo podem falhar no PostgreSQL com uma violação de unique (`23505`) na outra chave, porque o `ON CONFLICT` observa apenas a chave que o `matched by` cita. Execute a chamada de novo: a essa altura a linha já está lá, e a chamada tem sucesso. Dentro de uma transação sua, faça o dispose dela e execute a unidade de trabalho inteira de novo. O Goodb não tenta novamente por conta própria. `insert … { … } else discard`, sem `matched by`, observa todas as chaves.

### O que pode encontrar uma linha (`insert … matched by … else`)

- **Chave (`matched by`)**: cita a chave primária, uma constraint unique ou os membros de um [índice unique parcial](types-and-constraints.md#índices-unique-parciais) ou de um `unique` com [`distinct_nulls: false`](#uma-chave-que-pode-estar-ausente), em qualquer ordem; uma referência vale pela chave estrangeira dela, e `s.room.id` pela coluna daquela parte (`ORM090`). `matched by` é escrito também para a chave primária. Só `else discard` pode vir sem ele, e então significa qualquer chave unique; `else keep` ou `else update` sem `matched by`, e `matched by` sem `else`, são `ORM590`.
- **`where` depois de `matched by`**: escolhe entre dois índices unique parciais sobre os mesmos membros (`ORM512`). Ele corresponde à condição do índice (`ORM511`), e uma chave não parcial não aceita nenhum (`ORM514`). Com um único índice parcial, omita-o: o build o escreve. Um índice sobre a única chave `Int` ou `Long` junto com outros membros não é um alvo (`ORM093`) no SQLite; um projeto [somente para PostgreSQL](custom-types-and-database-features.md#um-schema-que-roda-só-no-postgresql) o aceita.
- **`else discard`**: deixa a linha existente intacta e retorna `null` (ou omite a linha em uma lista). Sem `matched by`, observa qualquer chave unique (e, no PostgreSQL, qualquer constraint de exclusão não deferrable: um [`postgres::no_overlap`](types-and-constraints.md#períodos-que-não-se-sobrepõem), ou um `EXCLUDE USING gist` adicionado em `postgres::sql`, mas não uma deferrable). Violações de `NOT NULL`, checks ou chaves estrangeiras continuam falhando.
- **`else keep`**: deixa a linha existente intacta e a retorna (a segunda instrução do lote, na mesma ida ao banco). Exige `returning` ou um binding `with` (`ORM581`). Não incrementa `@concurrency`. Sobre uma lista, membros opcionais no alvo (a menos que o `unique` diga `distinct_nulls: false`) e índices unique parciais são recusados (`ORM582`).
- **`else update`**: cada bloco é inteiro. Escreva `same` para copiar as atribuições do `insert` (exceto membros da chave primária, membros do `matched by` e atribuições `overwrite`); uma atribuição em `{ … }` prevalece sobre a copiada, e `except alias.member, …` deixa de fora um membro copiado (`ORM591` para um membro que não é copiado nem atribuído no bloco). Sem `same` nem `{ … }`, ou com um `same` que não deixa nada, é `ORM059`.
- **Em `else update` e `if`**: o alias é a linha **armazenada**; os parâmetros e o item da lista são o que está chegando. `=` aceita o que aceita em `set`, `+=` e `-=` alteram o valor armazenado, e `??=` preenche um ausente. Atribuir um membro do `matched by` é `ORM091`; atribuir um membro da chave primária é `ORM592`. Defaults não tocam a linha; um membro `@concurrency` contado recebe 1 a mais; `overwrite` e `@generated` são recusados; o alias não pode ser `excluded` (`ORM093`).
- **Condição (`if`)**: aceita membros da linha, parâmetros, membros do item da lista, `session.x` e literais — nenhuma outra entidade, nenhuma subquery, nenhuma agregação (`ORM093`), e precisa ler a linha armazenada (`ORM594`). Quando o `if` não é satisfeito, a linha permanece completamente intocada: nenhum valor muda, não há incremento de `@concurrency` e nenhum trigger de `UPDATE` dispara. **Uma comparação com um valor ausente (`NULL`) não é satisfeita**; escreva `r.seen_at is null || r.seen_at <= seen_at` se um valor armazenado ausente deve ser substituído. O que o método retorna quando recusado é escolhido pelo `else keep` ou `else discard` no final (padrão: `else discard`).
- **Chaves geradas**: `matched by` sobre uma chave primária `@generated` sem `overwrite` nunca encontra uma linha (`ORM160`). Em outra chave unique, funciona como de costume e `returning` dá a chave armazenada (no PostgreSQL, uma linha em conflito ainda consome um valor da sequence).
- **Permissões e locks (PostgreSQL)**: tanto `insert … else update` quanto `update … else insert` executam `INSERT … ON CONFLICT DO UPDATE`, então a role do banco precisa **das permissões de `INSERT` e de `UPDATE`** (e as policies `for: "insert"` e `for: "update"` se aplicam), mesmo quando a linha já existe. Quando o `if` não é satisfeito, o PostgreSQL ainda mantém o lock da linha em conflito durante a transação.

### Uma chave que pode estar ausente

Um [`unique` com `distinct_nulls: false`](types-and-constraints.md#nulos-que-são-iguais) toma dois valores ausentes por um só, e o `matched by` o segue: um valor ausente encontra a linha cujo membro está ausente.

```goql
module canteen

entity Menu {
  id: Uuid @primary
  room_id: Uuid?
  week: Date
  meals: String

  rules {
    unique(room_id, week, distinct_nulls: false)
  }
}

# Without a room, it is the menu of the whole house, and there is one for each week.
mutation save_menu(id: Uuid, room_id: Uuid?, week: Date, meals: String) {
  update Menu m matched by m.room_id == room_id, m.week == week {
    m.meals = meals
  } else insert same {
    m.id = id
  }
}
```

- **Um `null` passado por engano altera a linha que não tem valor.** Nada o impede: o `unique` diz que a linha é essa.
- Todas as formas acima o aceitam, também sobre uma lista, onde dois itens sem o membro são [uma chave repetida](#uma-chave-repetida-em-uma-lista). Uma lista com `else update` ou `else keep` precisa atribuir cada membro da chave: escreva `m.room_id = null` para nenhum (`ORM582`).
- Só o `matched by` faz isso. Em um `where`, `m.room_id == room_id` com um valor ausente não encontra linha alguma, e sobre um `unique` sem `distinct_nulls: false` um valor ausente não encontra nenhuma.
- Não declare outra chave sobre os mesmos membros. O `matched by` cita essa outra, a constraint ou o índice parcial sem `distinct_nulls: false`, e um valor ausente passa a depender do banco: um `insert` encontra a linha sem valor no PostgreSQL, e é recusado pelo índice com `distinct_nulls: false` no SQLite. O `where` escolhe entre os parciais. O build avisa de uma chave que aquela com `distinct_nulls: false` torna desnecessária (`ORM705`), exceto em um projeto somente para PostgreSQL.

### O que pode não encontrar nenhuma (`update … matched by … else insert`)

- `matched by` dá os valores da chave apenas com `==` (`p.path == path, …`, mais um `where` opcional para um índice parcial); a linha nova obtém a chave dali. `update … matched by` sem `else insert`, ou sobre uma lista, é `ORM590`. O mesmo vale para um valor de chave que possa estar ausente (`null`, um `name: Type?`, um membro opcional de um record, um valor `with` opcional): um valor ausente não encontra nenhuma linha, e cada chamada inseriria mais uma. Sobre um `unique` com [`distinct_nulls: false`](#uma-chave-que-pode-estar-ausente), o valor de um membro opcional pode estar ausente. Um valor calculado (`a ?? b`, uma função) não é avaliado.
- Uma referência na chave é comparada inteira com a chave dela (`m.team == team`, com `team: Team`) ou pelas partes próprias que a chave tem (`m.team.id == team_id`; `t.seat.zone == zone, t.seat.number == number`). Uma parte que a chave deixa de fora, como em `unique(seat.zone)`, é atribuída em `else insert`.
- O `where` de um índice parcial apenas escolhe o índice: ele não filtra a linha que é atualizada. Uma linha nova que não o satisfaz fica fora do índice, então a próxima chamada não a encontra e insere outra. Atribua em `else insert` os membros que o `where` lê.
- `else insert same` copia as atribuições `=` do bloco `update`. Um `+=`, `-=`, `??=`, uma atualização de chave de map ou um valor que lê a linha armazenada não tem significado em uma linha nova (`ORM593`) até que `{ … }` o atribua ou `except` o cite.
- Todo membro obrigatório sem default precisa ter um valor para a linha nova, **mesmo quando a linha quase sempre existe**: tanto o PostgreSQL quanto o SQLite validam primeiro a linha nova proposta.
- `else insert` não aceita `if`, `keep` nem `discard` (`ORM594`); escreva atualizações condicionais pelo lado do `insert`.

### O que o método retorna

| Quando a linha existe | A linha | Uma linha (`returning`) | Uma lista (`returning`) |
| --- | --- | --- | --- |
| `else keep` | permanece | linha armazenada | linha armazenada |
| `else discard` | permanece | `null` | omitida |
| `else update` / `update … else insert` | muda | linha alterada | linha alterada |
| `else update if …`, recusado | permanece | conforme o `else` final (`null` ou linha armazenada) | conforme o `else` final (omitida ou linha armazenada) |

Sem `returning`, todas as formas retornam `ValueTask<int>`, o número de linhas gravadas (`1` para um `insert` simples ou `else update`, `1` ou `0` para `else discard` ou `else update if …`); uma linha que permaneceu não é contada. O que pode ser `null` é recusado em um binding `with` (`ORM092`) e no `returning` de um único membro opcional (`ORM093`). A linha anterior (`old`) não está disponível (`ORM093`). As palavras novas (`matched`, `same`, `except`, `keep`, `discard`) são keywords apenas nessas cláusulas e continuam utilizáveis como nomes de membros, parâmetros e aliases.

## Records como parâmetros

Um `record` é um tipo com membros e sem tabela, chave ou vida própria. Ele é declarado no nível de um módulo, e uma mutation recebe um, ou uma lista deles, como parâmetro:

<!-- example:define venue_shift goql
entity Venue {
  tenant_id: Uuid;
  id: Uuid;

  rules {
    primary(tenant_id, id);
  }
}

entity VenueShift {
  tenant_id: Uuid;
  id: Uuid;
  venue: Venue by (tenant_id shared, id);
  name: String;
  starts_at: Time;
  ends_at: Time?;

  rules {
    primary(tenant_id, id);
  }
}
-->

<!-- example:define new_shift goql
record NewShift {
  id: Uuid;
  name: String;
  starts_at: Time;
  ends_at: Time?;
}
-->

<!-- example:uses venue_shift -->
```goql
record NewShift {
  id: Uuid
  name: String
  starts_at: Time
  ends_at: Time?
}

mutation add_shift(tenant_id: Uuid, venue: Venue, shift: NewShift) {
  insert VenueShift s {
    s.tenant_id = tenant_id
    s.id = shift.id
    s.venue = venue
    s.name = shift.name
    s.starts_at = shift.starts_at
    s.ends_at = shift.ends_at
  }
}
```

`NewShift` é um `sealed partial record` do C# (`public`, ou como `GoodbAccessibility` disser), e `shift: NewShift` recebe um. `shift.member` é escrito em qualquer lugar onde um parâmetro do tipo daquele membro possa estar. Um membro que guarda uma referência a uma entidade com chave composta é essa chave (`venue: VenueKey`), e é escrito inteiro. O record em si não é um valor (`ORM441`), um membro que ele não tem é `ORM444`, e uma query só recebe um record como faz uma [coleção de records](references-and-collections.md#coleções-com-tabela-própria).

## Um insert a partir de uma lista

`from item in list` grava uma linha para cada item de um parâmetro do tipo `List<Record>`:

<!-- example:uses venue_shift, new_shift -->
```goql
mutation add_shifts(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
  insert VenueShift s from row in shifts {
    s.tenant_id = tenant_id
    s.id = row.id
    s.venue = venue
    s.name = row.name
    s.starts_at = row.starts_at
    s.ends_at = row.ends_at
  }
}
```

É **uma única instrução**, cujo texto não muda com o número de itens: o PostgreSQL lê um array para cada membro usado (`unnest`), e o SQLite um array JSON (`json_each`). Tudo o que um `insert` simples preenche é preenchido, e ou todas as linhas são gravadas ou nenhuma.

- Sem `returning`, o método dá `ValueTask<int>`, o número de linhas gravadas. Com `returning`, ele dá `ValueTask<IReadOnlyList<T>>`. Sem `order by`, **a ordem das linhas não é garantida**: leve junto a chave, ou o que quer que diga de qual item uma linha veio. Acrescente `order by row` (usando o alias do item) depois de `returning` para obter as linhas na ordem exata da lista de entrada:

  <!-- example:uses venue_shift, new_shift -->
  ```goql
  mutation add_shifts_ordered(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
    insert VenueShift s from row in shifts {
      s.tenant_id = tenant_id
      s.id = row.id
      s.venue = venue
      s.name = row.name
      s.starts_at = row.starts_at
    }
    returning s
    order by row
  }
  ```

  - Só o alias do item, sozinho, é aceito — nenhum membro, direção ou segundo item (`ORM578`). `order by` sem `from … in` ou sem `returning` é `ORM579`; uma entidade sem chave primária é `ORM580`.
  - O Goodb casa linhas com itens pela chave primária (calculada uma vez em uma CTE materializada para defaults, ordenada pela coluna identity para `@generated` sem chamar `nextval`), ou pelo alvo do `matched by` em `else update` / `else keep`, sem exigir a chave no `returning`. No SQLite, `order by row` insere uma linha por vez dentro de uma transação ou savepoint, de modo que a ordem vale por construção e uma falha em qualquer item não deixa nada.
  - Com `else discard` (ou `else update … if …` sem `else keep`) e `order by row`, itens descartados não produzem linha e as linhas restantes mantêm a ordem relativa (a posição *i* do resultado deixa de ser o item *i*).
  - Se um trigger substituir a chave de modo que uma linha gravada não corresponda a nenhum item da entrada, o método lança `InvalidOperationException` e proíbe o commit de uma transação de sessão ativa.
  - A instrução roda uma vez quando se faz await da chamada — ignorar a lista retornada ainda grava as linhas, e enumerá-la duas vezes nunca grava de novo.
- Uma lista vazia não grava nada e não envia nada. Uma lista ou um item nulo lança `ArgumentNullException`.
- Uma posição que um insert calcula (`index:`) segue a ordem da lista, para cada dono, depois das posições que o dono já tem. Dois inserts ao mesmo tempo podem obter as mesmas posições, como podem dois inserts simples; um `unique` sobre o dono e a posição recusa o segundo, inteiro.
- Uma referência que compartilha membros da linha e recebe a chave de outro dono recusa a instrução inteira (`SharedPartMismatchException`).
- `matched by … else` (`else discard`, `else keep`, `else update`) se aplica a cada item. Em `else update`, `row.name` é o valor que o item teria gravado, então o insert precisa atribuir aquele membro, como ele é, a uma coluna do tipo dele, e uma referência que compartilha membros da linha não é lida (`ORM445`). Uma chave repetida na lista com `else update` lança [`DuplicateKeyInListException`](#uma-chave-repetida-em-uma-lista) nos dois bancos e não grava nada — também com `if`, porque a própria instrução verifica os itens por chave. Com `else keep`, ou com `else update` e `order by row`, um alvo com um membro opcional (a menos que o `unique` diga `distinct_nulls: false`) ou um índice unique parcial é recusado (`ORM582`).
- Depois de um binding `with`, uma lista é inserida depois do pai dela. Um binding não guarda muitas linhas (`ORM443`). Antes do último comando de uma mutation, o que a lista retorna é descartado.
- `from … in` só aceita um parâmetro que seja uma lista de records (`ORM442`): uma lista de valores simples não serve. Ele não é escrito em uma migration, não grava uma coleção com `table:` e lê no máximo 64 membros (`ORM443`).

### Uma chave repetida em uma lista

```csharp
try
{
    await session.SaveShifts(tenantId, venue, shifts);
}
catch (DuplicateKeyInListException duplicate)
{
    // duplicate.Entity "roster.Shift", duplicate.Members ["id"]
    // duplicate.Position is the 0-based index of the second item with that key, or null when not reported
    // duplicate.InnerException holds the provider failure
}
```

Todo `insert … from … in … matched by … else update` (com ou sem `if`, com ou sem `returning`, com ou sem `order by row`, com `else discard` ou `else keep`, e sobre um índice unique parcial) lança `DuplicateKeyInListException` quando dois itens da lista compartilham a chave de conflito, sem deixar nada da instrução gravado — também dentro de um lote, de um bloco `atomic` ou de uma transação do chamador. A mensagem cita a entidade, os membros que o `matched by` cita, o parâmetro da lista e a posição quando conhecida, e nunca inclui nenhum valor de chave.

- `Position` é preenchida sempre que o banco de dados a informa sem custo extra (sempre no SQLite, e no PostgreSQL sempre que a própria instrução verifica duplicatas, como com `if`); quando o PostgreSQL gera `21000` diretamente em um `else update` incondicional, `Position` é `null`.
- Um `insert` simples a partir de uma lista (sem `else update`) encontra a constraint unique da tabela como de costume e mantém a exceção do provider (`PostgresException` `23505` / `SqliteException` `19`). `else discard` e `else keep` sem `else update` ainda aceitam chaves repetidas na lista.

### Quanto custa

Medido em uma máquina (arm64, 4 núcleos, o servidor em um container local), cada forma em uma transação que sofre rollback (`InsertManyRows` nos dois projetos de benchmark):

| Linhas | PostgreSQL, lista | PostgreSQL, loop | SQLite, lista | SQLite, loop |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 0,50 ms | 0,22 ms | 0,12 ms | 0,07 ms |
| 100 | 0,99 ms | 12 ms | 0,42 ms | 1,6 ms |
| 10 000 | 46 ms | 1 121 ms | 42 ms | 155 ms |

Uma lista de uma linha custa mais que um insert simples, cerca de duas vezes em qualquer um dos bancos. Portanto:

- **Onde há sempre uma linha, escreva um `insert` simples**, com os valores ou um record como parâmetro.
- **Onde o chamador tem uma coleção** (uma importação, os itens de um pedido), escreva o insert a partir de uma lista, mesmo que ela muitas vezes tenha um item só. É uma instrução e uma ida ao banco, não importa quantas linhas grave, todas ou nenhuma; um loop de inserts simples custa uma ida ao banco por linha, e só os mantém juntos dentro de uma transação.

## Vários comandos e `atomic`

Uma mutation executa os comandos na ordem em que são escritos e dá o que o último dá. Um comando antes do último que nenhum `with` vincula é executado, e o que ele retorna é descartado. Um `insert` nessa posição que não grava nenhuma linha, como sob um trigger que o suprime, lança `InvalidOperationException`, porque ninguém veria a contagem dele; `else discard` e `else update … if` podem não gravar nenhuma. Como último comando, ele dá `0`.

**Vários comandos não são, por si sós, tudo ou nada.** Fora de uma transação, o que um deles gravou pode permanecer quando um posterior falha. `atomic { … }` diz quais comandos são tudo ou nada:

<!-- example:goql
entity Audit {
  id: Long @primary @generated;
  note: String;
}

entity Order {
  id: Uuid @primary;
}

entity Item {
  id: Uuid @primary;
  order: Order;
}

entity Seat {
  id: Uuid @primary;
  taken: Bool;
}

entity Reservation {
  id: Long @primary @generated;
  seat: Seat;
}
-->
<!-- example:allow-warning ORM585 -->
```goql
mutation place_order(id: Uuid, item: Uuid, note: String) {
  insert Audit a { a.note = note }   # commits on its own when the caller has no transaction

  atomic {                           # the same as atomic(mode: "transaction")
    with o = (insert Order x { x.id = id })
    insert Item i { i.id = item; i.order = o }
  }
}

mutation try_reserve(id: Uuid) {
  atomic(mode: "checkpoint") {       # needs a transaction of the caller; undoes the block alone
    update Seat s where s.id == id set { s.taken = true }
    insert Reservation r { r.seat.id = id }
  }
}
```

- O bloco dá o que o último comando dele dá, e é o resultado da mutation quando é a última coisa nela. `with total = atomic { … }` vincula esse valor.
- Um nome vinculado dentro de um bloco não é visto depois dele, e nenhum nome é declarado duas vezes em uma mutation.
- Não existe `on failure`: uma falha sempre sai da mutation como uma exceção. Por isso, um bloco dentro de um bloco é recusado (`ORM541`), assim como um bloco em uma query (`ORM542`), um que não termina em um comando (`ORM543`) e um modo diferente de `"transaction"` ou `"checkpoint"` (`ORM540`).
- `atomic` só é uma palavra especial onde um comando começa e `{` ou `(` vem em seguida: um parâmetro, um membro, uma função ou um alias com esse nome é lido como antes.
- **`ORM585` (warning):** uma mutation com mais de um comando de escrita que não estejam todos em um único bloco `atomic` gera um warning quando eles não podem ser enviados em uma única ida ao banco no PostgreSQL (por exemplo, porque um comando posterior precisa de uma chave `@generated` ou `@default(f())` de um `with` anterior), ou para qualquer mutation de escrita com vários comandos em um projeto cujo `GoodbDatabases` seja só `Sqlite`. O warning cita o primeiro comando que permaneceria gravado e aparece mesmo que o chamador sempre abra uma transação, já que o build não consegue ver isso; envolva os comandos em `atomic { … }` (o que não custa nada dentro de uma transação da sessão), ou deixe assim de propósito com `<NoWarn>$(NoWarn);ORM585</NoWarn>` no arquivo de projeto. Um comando único nunca gera o warning, mesmo quando o Goodb faz dele várias instruções, e tampouco uma mutation com `atomic(mode: "checkpoint")` (que já se recusa a rodar fora de uma transação).

O que cada modo envia e o que uma falha deixa está em [Sessões e transações](sessions-and-transactions.md#tudo-ou-nada-atomic).

## Fluxo de valores com with

`with` vincula o resultado de um comando para que um posterior possa usá-lo:

<!-- example:uses user, post -->
```goql
mutation create_user_with_post(
  uid: Uuid, email: String, created_at: DateTime, pid: Uuid, title: String) {
  atomic {
    with u = (insert User x {
      x.id = uid
      x.email = email
      x.created_at = created_at
    })
    insert Post p {
      p.id = pid
      p.title = title
      p.status = "draft"
      p.author = u
    }
    returning p.id
  }
}
```

Um binding guarda **um valor**, e o build verifica se o valor serve em cada membro ao qual é atribuído:

| O comando do binding | O valor |
| --- | --- |
| `insert` sem `returning` | A chave primária da linha nova |
| `returning x.member` de um `insert`, `returning one x.member` de um `update` ou de um `delete` | Esse membro, ou essa parte de uma referência (`x.author.id`) |
| O mesmo com uma referência, como `returning one x.author` | A chave dela, como um `insert` da outra entidade a dá. De uma referência `by` outra chave, é `ORM045`: ligue uma parte |
| `update` ou `delete` sem `returning` | O número de linhas afetadas (`Int`) |
| `returning x`, `returning { ... }` ou a lista de um `update` ou de um `delete` sem `one` | Nenhum: erro de build `ORM045` |

`ORM044` recusa um valor de tipo diferente do membro; um valor nullable para um membro obrigatório; e, para uma referência, uma contagem de linhas afetadas ou a chave de uma entidade diferente daquela para a qual a referência aponta. Um binding não dá acesso a campos, então `a.id` não é um valor: escreva `returning x.id` no binding.

Uma instrução posterior precisa do valor, por isso um `update` ou um `delete` com `returning one` em um binding que não corresponde a nenhuma linha é um erro: o método lança `InvalidOperationException`, e o bloco em volta é desfeito. Sem um bloco, o que os comandos anteriores gravaram permanece; em uma transação da sessão, a transação não pode mais receber commit. A última instrução da mutation segue [Returning](#returning): sem uma linha ela dá `null`, e o que os bindings gravaram é mantido.

## Fazendo o refresh de uma view materializada

Uma [view `@materialized`](queries.md#views-que-guardam-as-suas-linhas-materialized) mostra as linhas do último `refresh`
dela, que é uma instrução de uma mutation:

```goql
module sales

entity Sale {
  id: Uuid @primary
  shop: Int
  amount: Decimal
}

@materialized
view ShopTotal {
  from s in Sale
  group s by s.shop into g
  select { g.shop; total = sum(from s in g select s.amount) }

  rules {
    primary(shop)
  }
}

mutation refresh_shop_totals() {
  refresh ShopTotal
}

mutation refresh_beside_readers() {
  refresh ShopTotal concurrently
}

mutation forget_sale(id: Uuid) {
  atomic {
    delete Sale s where s.id == id
    refresh ShopTotal
  }
}
```

| | Quem lê a view nesse meio tempo | Outro `refresh` | Precisa de |
| --- | --- | --- | --- |
| `refresh View` | Espera, até a transação terminar (`ACCESS EXCLUSIVE`) | Espera | Nada |
| `refresh View concurrently` | Lê as linhas anteriores (`EXCLUSIVE`) | Espera | Um `primary`, ou um `unique` sem `where:`, nas `rules` da view (`ORM697`) |

- Ele enxerga o que as instruções anteriores gravaram, e o que sofre rollback traz de volta as linhas anteriores. O lock é
  mantido até a transação terminar, então escreva o `refresh` por último.
- **Ele não conta linhas.** Uma mutation sem mais nada retorna um `ValueTask` sem valor. Ao lado de outros comandos, ele
  não acrescenta nada: o último comando que não é um `refresh` dá o resultado.
- Um `refresh` conta como uma escrita para o [`ORM585`](#vários-comandos-e-atomic): um que falha deixa o que um round trip
  anterior gravou.
- **No SQLite nada é enviado**: a view sempre mostra as linhas atuais. A mutation funciona mesmo assim.
- Uma migration não tem `refresh`: ela cria a view com as linhas.
- `refresh` e `concurrently` são palavras só ali. Em todos os outros lugares, estão livres como nomes.

**A role da aplicação** só pode fazer refresh de uma view da qual é dona. A partir do PostgreSQL 17, o dono pode
permitir:

```sql
GRANT MAINTAIN ON "sales"."shop_total" TO app;
```

O Goodb não escreve nenhum `GRANT` assim. No PostgreSQL 15 e 16, o dono da view precisa executar o `refresh`, ou uma
função sua com `SECURITY DEFINER` faz isso.

## Chamando uma função que não devolve nada

Uma [função do banco de dados](custom-types-and-database-features.md#funções-do-banco-de-dados) declarada sem tipo não devolve
nada, e a chamada dela é um comando de uma mutation, como `f(…)` ou `module.f(…)`:

```goql
module bank

function lock_key(key: Long) = postgres::"pg_catalog.pg_advisory_xact_lock", sqlite::"lock_key"
function notify(channel: String, text: String) = postgres::"pg_notify", sqlite::"notify"

entity Account {
  id: Long @primary
  balance: Decimal
}

mutation charge(id: Long, amount: Decimal) {
  atomic {
    lock_key(id)
    update Account a where a.id == id && a.balance >= amount set { a.balance = a.balance - amount }
  }
}

mutation tell(text: String) {
  notify("accounts", text)
}
```

`charge` segura o lock da conta até o fim da transação. Outro `charge` da mesma conta espera em `lock_key`, e o `update`
dele então vê o que o primeiro gravou.

- Ela roda no lugar em que está, como um comando próprio. O que o banco devolve não é lido, seja `void`, um valor ou linhas.
- **Ela não conta linhas.** Uma mutation que só tem chamadas retorna um `ValueTask` sem valor (`Tell`). Ao lado de outros comandos, uma
  chamada não acrescenta nada: o resultado é o do último comando que devolve algo (`Charge` devolve a contagem do `update`).
- Um argumento é um parâmetro, um valor da sessão, um nome de um `with`, um literal, `now()` ou uma chamada que devolve um valor,
  conferido com o parâmetro como em toda chamada (`ORM373`).
- Ela conta como escrita para o [`ORM585`](#vários-comandos-e-atomic). O erro que a função levanta é a exceção do driver, e a transação
  não pode mais receber commit.
- Ela não é um valor: em uma condição, um `select`, um argumento, um `with` ou uma query, é `ORM374`. E uma função que devolve um
  valor não é um comando: sozinha, também é `ORM374`.
- Uma migration chama uma função assim em um bloco `sql`, que não precisa de declaração.

### Um lock até o fim da transação

`pg_advisory_xact_lock` e `pg_advisory_xact_lock_shared`, do PostgreSQL, seguram um lock até o fim da transação. Sem uma transação, o lock
já teria sumido antes do próximo comando. Por isso, uma mutation que chama uma delas **lança `InvalidOperationException` antes de enviar
qualquer coisa**, a menos que a chamada esteja em um `atomic` ou que a sessão tenha uma transação: a de `BeginTransactionAsync` ou a que veio com a
conexão.

- O bloco também precisa conter o que o lock protege: o que vem depois de um `atomic` roda quando o lock já sumiu, e nada avisa.
- **Uma chave nula não pega lock nenhum, e não é um erro.** Declare a chave como `Long`, e não `Long?`.
- O Goodb reconhece as duas pelo nome na declaração. Ele não enxerga uma função sua que pega o lock por dentro: chame essa em um `atomic`
  por conta própria.
- Em `REPEATABLE READ`, o `update` depois do lock pode falhar com `40001`: o que a transação lê é mais antigo que o lock.

O SQLite tem um escritor por vez e não precisa desse lock, mas a chamada não é pulada. O seu programa registra uma função que não
faz nada, e ali nada exige uma transação:

```csharp
ConfigureConnection = connection =>
    connection.CreateFunction("lock_key", (long key) => (string?)null),
```
