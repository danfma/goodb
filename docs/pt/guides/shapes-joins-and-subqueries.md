# Shapes, joins e subqueries

Carregamento de entidades relacionadas com shapes, projeção para os seus próprios tipos em C# com `into`, trabalho com referências e chaves compostas, joins, `let`, subqueries, agregações, queries sem linhas e locks de linha.

## Query com shape

Um shape seleciona um objeto com os seus relacionamentos, em uma única ida ao banco. Chaves depois de uma referência ou de uma coleção escolhem os membros dela:

<!-- example:define article goql
entity Person {
  id: Uuid @primary;
  name: String;
}

entity Article {
  id: Uuid @primary;
  title: String;
  writer: Person;
  tags: Bag<Tag>;
}

entity Tag {
  id: Uuid @primary;
  article: Article;
  label: String;
  owner: Person;
}
-->

<!-- example:uses article -->
```goql
query article_with_tags(id: Uuid) {
  from a in Article
  where a.id == id
  select one a {
    title
    writer: { name }
    tags: { id; label; owner: { name } }
  }
}
```

O resultado é uma árvore de records imutáveis: `Writer` é um record aninhado, que pode ser nulo quando a referência é opcional, e `Tags` é uma
coleção do [tipo com que foi declarada](references-and-collections.md#coleções), vazia quando não há elementos. O shape de um `Set`
precisa selecionar a chave dos elementos dele. Todo valor é lido exatamente como é através da entidade.

Uma query sem `stream` mantém a lista inteira na memória, coleções incluídas. Uma
[`stream query`](queries.md#listas-e-streams-explícitos-stream-query) mantém uma linha por vez, com as coleções dela inteiras.

- Os elementos de uma `List` vêm na ordem dela (`order`); os das outras coleções, em nenhuma ordem específica.
- Um shape é aninhado em no máximo 32 níveis, um caminho de membros como `a.writer.name` tem no máximo 32 membros depois do alias, e
  o nome do tipo depois de `into` tem no máximo 32 partes depois da primeira (`ORM001`).
- Um elemento pode selecionar referências em qualquer profundidade, mas não outra coleção (`ORM037`).
- A entidade da coleção precisa de uma referência de volta ao dono, como `Tag.article`: sem nenhuma (`ORM038`) ou com várias
  (`ORM039`), os elementos dela não podem ser distinguidos, a menos que a coleção o diga com
  [`owner:`](references-and-collections.md#owner).

Uma composição como `select { title = a.title; editor = a.editor.name }` também lê através de referências. Quando `editor` é opcional, o
membro é null em uma linha sem ele, então um record citado em `into` precisa declará-lo como anulável.

### Um membro em vez de um objeto

Uma coleção pode dar um membro dos seus elementos, sem um record em volta. Onde `Article` tem `tags: Bag<Tag>`:

<!-- example:uses article -->
```goql
query article_labels(id: Uuid) {
  from a in Article
  where a.id == id
  select one a { id; tags: label }
}
```

O nome antes dos dois-pontos é a coleção, e o depois é o membro. Sobre uma `List` ou uma `Bag`, `Tags` é uma
`IReadOnlyList` dos valores, e sobre um `Map`, um `IReadOnlyDictionary` da chave para o valor. O membro é um membro de valor, ou o id de uma referência simples (`owner.id`); um opcional dá valores opcionais. Um
objeto, uma coleção ou um caminho mais longo é `ORM304`. Um `Set` aceita apenas o membro que é a sua chave inteira, como `tags: id`,
que dá um `IReadOnlySet` dos ids.

## Para um tipo seu

Uma composição pode construir um tipo que você declara, como um record da sua camada de aplicação:

<!-- example:uses article -->
<!-- example:csharp
namespace MyApp;

public sealed record ArticleFeedDto(string AuthorName, string Headline);
-->
```goql
query article_feed(id: Uuid) {
  from a in Article
  where a.id == id
  select one { headline = a.title; authorName = a.writer.name } into MyApp.ArticleFeedDto
}
```

```csharp
public sealed record ArticleFeedDto(string AuthorName, string Headline);
```

Os membros são casados com os parâmetros do construtor **pelo nome**, e não pela posição: o código gerado é
`new ArticleFeedDto(Headline: ..., AuthorName: ...)`. O nome de um parâmetro é o nome do membro em PascalCase (`last_name`
preenche `LastName`), então uma classe cujos parâmetros de construtor são camelCase não casa. Um membro cujo nome o construtor
não tem (`CS1739`), um parâmetro obrigatório que nenhum membro preenche (`CS7036`) e um tipo errado (`CS1503`) são erros de build do C#
na chamada gerada.

### Um shape e seus objetos

A raiz de um shape, e cada objeto aninhado, para um ou para muitos, pode nomear o tipo que constrói, depois do seu `}`:

<!-- example:goql
entity Customer {
  id: Uuid @primary;
  name: String;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  items: Set<OrderItem>;
}

entity OrderItem {
  id: Uuid @primary;
  order: Order;
  quantity: Int;
}
-->
<!-- example:csharp
using System;
using System.Collections.Generic;

namespace Domain;

public sealed record Customer(Guid Id, string Name);
public sealed record OrderItem(Guid Id, int Quantity);
public sealed record Order(Guid Id, Customer Customer, IReadOnlySet<OrderItem> Items);
-->
```goql
query order(id: Uuid) {
  from o in Order
  where o.id == id
  select one o {
    id
    customer: { id; name } into Domain.Customer
    items: { id; quantity } into Domain.OrderItem
  } into Domain.Order
}
```

```csharp
public sealed record Customer(Guid Id, string Name);

public sealed record OrderItem(Guid Id, int Quantity);

public sealed record Order(Guid Id, Customer Customer, IReadOnlySet<OrderItem> Items);
```

- Cada `into` é independente. Um objeto aninhado sem ele mantém o record gerado, e um `into` em um objeto aninhado não pede nenhum
  na raiz, nem o contrário. O record da raiz ou de um nó cita o tipo do usuário por aquele tipo.
- O construtor é chamado com argumentos nomeados, como depois de uma composição, e os tipos não precisam de interface nem de referência ao
  Goodb. O SQL é o do shape sem `into`.
- O seu tipo pode ter um membro que nenhum record gerado pode, como `clone` ou `equals`; só um nome repetido é erro.
- Uma referência opcional sem linha dá `null`, então o parâmetro que ela preenche precisa aceitá-lo.
- Uma coleção mantém o tipo com que foi declarada: `IReadOnlySet`, `IReadOnlyList` ou `IReadOnlyDictionary` do seu tipo.
- **Um `Set` compara o seu tipo pela chave dos elementos dele**, que o shape precisa selecionar: pelas propriedades com os nomes dos
  membros da chave (`Id`; para uma chave que contém uma referência, `Owner.Id`), e não pelo `Equals` do tipo. Um tipo sem
  uma propriedade dessas é um erro do C# (`CS0117`). Classes, records e structs funcionam.

Uma query entre parênteses nomeia o tipo das suas linhas do mesmo jeito, depois do seu shape ou da sua composição:

<!-- example:goql
entity Customer {
  id: Uuid @primary;
  orders: Set<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  day: Date;
  total: Decimal;
}
-->
<!-- example:csharp
using System;

namespace Domain;

public sealed record OrderSummary(Guid Id, decimal Total);
-->
<!-- example:wrap
query recent_orders() {
  from c in Customer
  /* block */
}
-->
```goql
select {
  recent = (from o in c.orders order by o.day descending take 3 select o { id; total } into Domain.OrderSummary)
}
```

Uma query de um grupo aceita `into` como qualquer outra. `returning` não aceita shape nem `into`.

`into` vem depois de um shape ou de uma composição. Depois de um `select` de uma entidade, de membros (`{ a.id; a.title }`) ou de um valor, é
`ORM059`; depois de um único membro de uma coleção (`tags: label into T`), cujos elementos são valores, `ORM400`; e em uma query entre
parênteses cujas linhas não são membro do resultado, como a fonte de um `count`, `ORM401`.

Um membro chamado `into` que vem depois de um shape aninhado na mesma linha precisa de `;`: `writer: { name }; into`.

## A chave de uma referência

A linha que referencia guarda a chave do alvo, então ler apenas membros dessa chave não faz join com nada:

<!-- example:define badge goql
entity User {
  id: Long @primary;
}

entity Badge {
  id: Long @primary;
  owner: User;
}
-->

<!-- example:uses badge -->
```goql
query badges_of(owner: Long) {
  from b in Badge
  where b.owner.id == owner
  order by b.owner.id
  select b { id; owner: { id } }
}
```

Isso vale em `where`, `order by`, `select`, shapes, `let`, agregações e no `where` de um `update` ou de um `delete`, para
uma chave de um membro ou de vários. Uma referência opcional que não está lá é lida como `null`, como através de um join.

O join com o alvo é feito quando algo mais é lido dele: outro membro, uma coleção ou um shape que cite um dos dois. O
join é da linha inteira, então um shape como `owner: { id; name }` lê o `id` também da linha juntada.

Um valor é lido através do join mesmo assim: quando uma parte da chave é ela própria uma referência que compartilha uma coluna com
outra parte, o membro que ela compartilha (`p.slot.shelf.buffet.id`, para o qual `p.slot.buffet.id` não faz join com nada).

O que é lido da linha é o que a linha contém, possa o alvo ser lido ou não. Onde um join deixaria uma linha de fora,
ler só a chave a mantém:

- em um banco que não tem chave estrangeira para a referência ([baseline](existing-databases.md#migrations-o-baseline)), uma linha
  que aponta para linha nenhuma;
- uma linha que aponta para uma que uma [policy](multi-tenancy.md) do alvo esconde. A policy da entidade da linha
  vale como sempre, mas a policy do alvo não filtra as linhas que o referenciam. Para manter apenas as linhas cujo alvo a
  sessão consegue ler, leia um membro dele que não seja da chave, ou diga a condição na entidade que referencia.

## Referências a uma chave composta

Uma [referência a uma entidade com chave composta](references-and-collections.md#referências-a-uma-chave-composta) é usada como qualquer outra. Cada
forma funciona com todas as colunas dela:

<!-- example:goql
entity Slot {
  row: Int;
  column: Int;
  label: String;

  rules {
    primary(row, column);
  }
}

entity Reservation {
  id: Uuid @primary;
  slot: Slot;
}
-->
```goql
query by_slot(slot: Slot) {
  from r in Reservation
  where r.slot == slot
  order by r.slot
  select { id = r.id; row = r.slot.row; label = r.slot.label }
}
```

| Forma | O que faz |
| --- | --- |
| `r.slot = slot` | grava todas as colunas; um parâmetro ou um binding de `with` que contém uma chave de `Slot` |
| `==`, `!=` | iguais quando todas as colunas são, diferentes quando alguma é |
| `is null`, `is not null` | como em qualquer membro opcional |
| `r.slot.row` | lido da própria linha, sem join |
| `r.slot.label` | um join, em todas as colunas |
| shapes, `join`, `let`, `order by` (na ordem da chave), `matched by`, coleções | todas as colunas |

**Um parâmetro** cujo tipo é uma entidade contém uma chave dela: `student: Student` é `StudentKey` em C#, `slot: Slot` é
`SlotKey`, e `room: Room by (tenant_id, code)` é `RoomByTenantIdAndCode` (`?` e `= null` funcionam como em um valor; `shared` é
recusado em chaves de parâmetro e de `record` com `ORM633`, assim como `by (…)` em algo que não é entidade ou em uma chave que não casa). Um nome que
vários outros módulos declaram leva o módulo dele, `venue: hall.Venue` (`ORM043`). Uma lista de entidades é recusada (`ORM555`):
um parâmetro `List` contém apenas tipos de valor e scalars, ou [records](mutations.md#um-insert-a-partir-de-uma-lista) em uma mutation
(os próprios records podem declarar membros com chave de entidade de PK simples, de PK composta e `by (…)`). Em qualquer lugar onde se espera um único valor
escalar, como em `<` ou `+`, uma referência é `ORM342`: cite uma das partes dela.

## Uma referência comparada com a sua chave

Uma referência contém uma chave tipada, e `==` / `!=` compara chaves do mesmo tipo (`b.owner == owner`, `b.room == room`),
lendo as colunas da linha sem join. Comparar uma referência diretamente com um valor escalar simples é `ORM634` (cite a
parte, `b.owner.id == owner_id`, ou declare o parâmetro como a chave da entidade, `owner: User`); comparar tipos de chave incompatíveis
(como `RoomKey` com `RoomByTenantIdAndCode`) é `ORM635`.

<!-- example:uses badge -->
```goql
query badges_of(owner: User) { from b in Badge where b.owner == owner select b }
```

Selecionar uma referência em um shape (`select b { id; owner }`) ou em uma composição (`select { b.id; b.owner }`) projeta a chave
tipada (`UserKey`, `RoomByTenantIdAndCode`, anulável quando opcional). Ler uma parte contida (`b.room.code`) lê a linha sem
join; ler outro membro (`b.room.name`) faz join com `Room` por todos os pares da chave. Coleções de referência inversa
(`bookings: Set<Booking>` em `Room`) também se correlacionam por todos os pares da chave da referência.

## Referências que compartilham membros

Uma [referência que compartilha membros do dono](references-and-collections.md#referências-que-compartilham-membros-do-dono) é lida,
comparada e seguida com todos os pares de colunas. Ela pode ser gravada como uma chave inteira (`e.student = student`, que
grava as colunas próprias da referência e verifica as partes compartilhadas) ou por suas próprias partes (`e.student.id = student_id`):

<!-- example:goql
entity Student {
  id: Uuid @primary;
  tenant_id: Uuid;

  rules {
    unique(tenant_id, id);
  }
}

entity Enrollment {
  id: Uuid @primary;
  tenant_id: Uuid;
  student: Student by (tenant_id shared, id);
}
-->
```goql
mutation move(id: Uuid, tenant: Uuid, student: Student) {
  update Enrollment e where e.id == id && e.tenant_id == tenant set { e.student = student }
}
```

- **Gravação por chave:** `e.student = student` grava só `student_id` (atribuir um valor simples ou um tipo de chave que não casa é
  `ORM635`). O membro compartilhado é atribuído pelo seu próprio membro (`e.tenant_id = …`), e um `insert` que o omite é
  o mesmo erro que para qualquer membro obrigatório. Quando a chave do alvo carrega uma parte compartilhada (por exemplo, `RoomByTenantIdAndCode`),
  **as partes compartilhadas dela precisam casar com as da linha**, ou a chamada lança [`SharedPartMismatchException`](#uma-chave-de-outro-dono).
  O mesmo vale para copiar outra referência (`e.mentor = e.other`) e para o `update` de um conflito. Uma referência
  opcional definida como `null` não é comparada.
- **Gravação por partes:** `b.room.code = code` grava as colunas próprias da referência diretamente a partir de valores simples. Todas as partes
  próprias precisam ser atribuídas; atribuir uma parte compartilhada (`b.room.tenant_id = …`), omitir uma parte própria, misturar atribuição
  inteira e por partes, ou atribuir diretamente a uma referência toda compartilhada (`b.room = …`) é `ORM636`. Também é
  `ORM636` um `null` ao lado de um valor nas partes de uma mesma referência opcional (`b.seat.row = null; b.seat.col = 1`), que existe inteira ou
  não existe: escreva `b.seat = null`. De um parâmetro que pode faltar só o banco sabe, e o `CHECK` dele recusa a metade.
- **Bindings de `with`:** um binding de `with` de um `insert` sem `returning` contém a chave primária da entidade (`<Entity>Key`).
  Atribuir esse binding a uma referência que aponta por outra chave (`by (code)`) é `ORM637`: pegue a parte referenciada
  do `insert` (`returning r.code`) e atribua por partes (`b.room.code = code`).
- `r.a == r.b` entre duas referências com o mesmo tipo de chave compara todos os pares.
- Um `Set` delas em um shape seleciona todos os membros da chave do elemento, o compartilhado incluído.

### Uma chave de outro dono

```csharp
try
{
    await session.Move(id, tenant, student); // student.TenantId has to be the tenant of the enrollment
}
catch (SharedPartMismatchException mismatch)
{
    // mismatch.Entity "school.Enrollment", mismatch.Reference "student", mismatch.Member "tenant_id"
    // mismatch.Position is the 0-based index in an insert from a list, or null otherwise
}
```

Nenhuma linha é gravada, nem mesmo por um `update` que alcança várias linhas das quais uma difere. A exceção não cita nenhum valor, e
não é a cara de "nenhuma linha foi encontrada": isso continua sendo uma contagem 0 ou um resultado nulo. Para um item de um `insert` a partir de uma lista,
`Position` dá o índice do item, começando em zero, e a mensagem também cita o índice e o parâmetro de lista; sem uma
lista, ou quando foi o banco que achou a divergência, `Position` é `null`.

- Quando a instrução dá os dois valores, eles são comparados antes de qualquer coisa ser enviada, então uma transação sua continua podendo
  fazer commit. Uma data e hora é comparada até o microssegundo, como é armazenada. Parâmetros, membros de um
  `record` (para uma lista, os de cada item), literais, valores da sessão e a chave de um binding de `with` são valores que ela dá, e a instrução dá o membro compartilhado de um destes modos:
  - atribuindo-o (`e.tenant_id = tenant`);
  - no `where` de um `update`, comparando-o com `==`, sozinho ou unido por `&&`
    (`where e.tenant_id == tenant && e.id == id`, ou pela chave de uma referência, `e.holder.id == holder`);
  - para `else update`, gravando-o no insert onde o `matched by` o contém
    (`matched by e.tenant_id, e.id`).
- Como em um `insert`, a comparação vem primeiro, sejam quais forem as linhas que existam. Um `update` que não alcançaria nenhuma linha lança a exceção
  em vez de responder 0 ou null. Um upsert cujo `update` do conflito recebe uma chave de outro dono também lança quando
  não há conflito, embora só o insert dele tivesse sido aceito: nada é inserido.
- Onde só o banco conhece o valor, a instrução o compara, sem outra ida ao banco: o `where` não o
  fixa (`||`, `!=`, um intervalo, um cálculo, um valor de outro tipo), o valor é um binding de `with` que pode ser null, ou
  é, ou é comparado através de, um `String` em uma coluna de outro [tipo](custom-types-and-database-features.md#tipos-de-coluna), que pode
  comparar de um modo diferente do C#. Ela
  falha como qualquer instrução falha: **a transação acabou**, e
  [não pode fazer commit](sessions-and-transactions.md#depois-de-um-erro). O PostgreSQL registra a falha no log como um boolean
  inválido (`22P02`), com um texto que cita o membro.
- Depois que um binding de `with` rodou, uma divergência desfaz o bloco [`atomic`](sessions-and-transactions.md#tudo-ou-nada-atomic)
  que contém os dois comandos. Sem um bloco, o que o binding gravou permanece; em uma transação da sessão, a
  transação não pode mais fazer commit.

## Joins

<!-- example:goql
entity Order {
  id: Uuid @primary;
  code: String;
}

entity Product {
  id: Uuid @primary;
  code: String;
  price: Decimal;
}
-->
```goql
query priced_orders() {
  from o in Order
  left join p in Product on o.code == p.code
  order by o.id
  select { id = o.id; price = p?.price }
}
```

A condição `on` compara um membro da linha juntada com nomes lidos antes dela. O alias de um `left join` pode não ter linha, então os
membros dele são lidos com `?.` (`ORM141`), e `?.` não é escrito em nenhum outro lugar (`ORM142`). `where p is null` mantém as linhas sem
correspondência. As coleções dele são escritas do mesmo jeito, como em `(from l in p?.lines select l.id)`, e são vazias onde não há linha. Selecione os membros de uma linha juntada; a linha como um todo não é selecionada.

Um `join` segue uma referência ou uma coleção de uma linha lida antes dele, e não precisa de `on`: a referência já diz como as duas são juntadas.

<!-- example:goql
entity Owner {
  id: Int @primary;
  name: String;
}

entity Job {
  id: Int @primary;
  title: String;
  owner: Owner;
  backup: Owner?;
  steps: Bag<Step>;
}

entity Step {
  id: Int @primary;
  job: Job;
  minutes: Int;
}
-->
```goql
query jobs_of(name: String) {
  from j in Job
  join o in j.owner
  where o.name == name
  order by j.id
  select { j.title; owner = o.name }
}

query long_steps() {
  from j in Job
  left join s in j.steps on s.minutes > 60
  order by j.id
  select { j.title; minutes = s?.minutes }
}
```

```sql
FROM "job" "j" INNER JOIN "owner" "o" ON "j"."owner_id" = "o"."id"
FROM "job" "j" LEFT JOIN "step" "s" ON "s"."job_id" = "j"."id" AND "s"."minutes" > $1
```

- O caminho começa em uma linha lida antes dele e pode passar por referências, como em `join c in j.owner.company`. Ele é escrito com `.`, também depois
  do alias de um `left join`. Uma chave de vários membros é juntada inteira.
- `join` deixa de fora as linhas que não têm a outra, como onde uma referência opcional está vazia. `left join` mantém essas linhas.
- O `on` é para o que a relação não diz. Um `on` que a diz de novo é um erro, que mostra o caminho a escrever (`ORM711`).
- Depois de `join o in j.owner`, `j.owner` é a linha de `o`, e a tabela é juntada uma vez só: `j.owner.name` e `select j { owner: { name } }` também leem essa linha. Depois de um `left join`
  com `on`, ou de uma referência que não é opcional, as duas podem diferir, e a tabela é juntada duas vezes.
- Depois de `join b in j.backup`, `j.backup.company` e `b.company` são dois joins, e não a mesma coisa: onde a empresa falta ou uma política a esconde, o primeiro é nulo e mantém
  a linha, e o segundo tira a linha do resultado.
- Uma coleção de valores, uma com `table:` e uma coleção nomeada por um `let` não são seguidas (`ORM140`).

Ainda não são suportados, e são informados como tal (`ORM140`): agrupamento, janelas, travessia, um segundo `from`, um parâmetro de lista ou uma coleção
como fonte da query externa. Uma mutation não lê coleção (`ORM140`, ou `ORM065` para uma citada sozinha); `let` e `join` são erros de sintaxe ali (`ORM001`),
assim como todas as formas desta seção em um `check`.

## Let

Um `let` depois de `from` é um valor para cada linha. Um `let` antes de `from` é um valor para a query inteira.

<!-- example:define customer_orders goql
entity Customer {
  id: Uuid @primary;
  name: String;
  limit: Decimal;
  orders: Set<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  day: Date;
  total: Decimal;
  code: String;
  status: String;
  open: Bool;
}
-->

<!-- example:uses customer_orders -->
```goql
query spent_within_limit() {
  from c in Customer
  let spent = sum(from o in c.orders select o.total)
  where spent <= c.limit
  order by spent descending, c.id
  select { name = c.name; left = c.limit - spent }
}
```

<!-- example:uses customer_orders -->
```goql
query share_of_the_day(day: Date) {
  let total = sum(from o in Order where o.day == day select o.total)
  from o in Order
  where o.day == day
  order by o.id
  select { o.id; share = o.total / total }
}
```

### Antes de `from`

O valor é um parâmetro, um valor da sessão, um literal, uma chamada, uma agregação sobre uma query própria, um `let` anterior
ou uma expressão feita deles. Ele não lê nenhuma linha do `from` abaixo dele. Toda cláusula e toda query interna podem lê-lo,
menos `skip` e `take`, que precisam de um parâmetro ou de um número. As linhas de uma query não são um valor: escreva
`max(from o in Order select o.day)`.

- Uma função do banco é chamada no máximo uma vez, e nenhuma quando nada lê o valor. Com `let t = unaccent(text)` e uma
  `function unaccent` declarada, `where o.name == t` consegue fazer busca pelo índice de `name`.
- Um valor calculado a partir de um que lê linhas ou chama uma função também é calculado uma vez só, e um índice atende a uma condição
  com ele, também [sob uma policy](queries.md#o-instante-de-uma-data-e-de-uma-hora). Ele é escrito onde é lido em uma view, entre
  parênteses sob um `when`, e no SQLite quando lê `now()`. Assim também é, em todo lugar, um que é calculado só a partir de parâmetros:
  um índice o atende do mesmo jeito, menos um com `??` sob uma policy quando `plan_cache_mode` força planos genéricos.
- Sem nenhuma linha, `count` e `sum` são 0. `average`, `min` e `max` ficam ausentes, então uma comparação com um deles não
  mantém nenhuma linha.
- **Entre parênteses**, como em `(let n = new_id() from o in c.orders select { o.id; n })`, é um valor para cada linha ao redor
  dos parênteses, quer a query leia essa linha ou não. O mesmo vale em `count(let n = … from …)`.
- Não há lugar para calcular uma chamada uma vez para cada linha ao redor em uma mutation, depois de um `group`, no `on` de um
  `join`, em uma cláusula com `when` ou em um lado de `? :`, `??`, `&&` ou `||` que nem sempre é calculado. Uma função
  [`@pure`](custom-types-and-database-features.md#uma-função-pura) é chamada ali onde o valor dela é lido. Outra é `ORM703`: dê nome ao valor com um `let` depois do `from` ao
  redor, ou passe-o como parâmetro.

Um `let` de uma query entre parênteses dá nome às linhas dela. Elas são lidas onde o nome é usado, com o SQL que a query teria
ali, também quando toda função do banco que ela chama é [`@pure`](custom-types-and-database-features.md#uma-função-pura).

Uma query que chama outra função e é lida mais de uma vez tem as linhas dela uma única vez, então um `tag = new_id()` dela é o
mesmo em todo lugar. Isso tem um custo: um filtro fora da query com nome lê todas as linhas dela, sem índice. Escreva o filtro
dentro dos parênteses, ou `@pure` antes da função, se ela dá o mesmo para os mesmos argumentos.

- Em um laço, como depois do `from` externo, ela tem as linhas dela uma vez para cada linha ao redor, quer leia essa linha ou
  não. Todas as linhas da query ficam em um só valor da linha ao redor, então uma query longa custa memória para cada uma.
- É `ORM703` onde uma chamada não tem lugar no laço, e onde a query seleciona um `Bytes`. Dê nome a ela antes do `from`
  principal, ou leia-a uma única vez.
- Ela seleciona valores, ou a linha inteira de uma entidade. Uma que seleciona uma referência, como `o.customer`, é `ORM703`
  quando é lida mais de uma vez. Selecione cada valor como um membro, ou leia-a uma única vez.

No SQLite, um `now()` dentro de uma query com nome ou de uma agregação que é calculada uma vez pode ser alguns milissegundos
posterior a outro `now()` do comando. `let at = now()` é o mesmo em todo lugar.

### Depois de `from`

Um valor lido uma única vez é escrito onde é lido. Um que é lido duas vezes ou mais é calculado uma vez para cada linha:
`let id = new_id()` é outro em cada linha, e o mesmo onde quer que a linha o leia. Uma leitura em uma agregação, em uma query
entre parênteses ou no `order by` antes de um `skip`, `take` ou `pick` conta como duas, e o mesmo vale para um argumento que o
corpo de uma função lê duas vezes.

- Ele é calculado antes que qualquer `? :`, `??`, `&&` ou `||` que o leia seja avaliado. Então uma chamada que pode falhar,
  como a raiz quadrada de um número que pode ser negativo, deve ficar dentro do ramo, e não no `let`.
- Uma chamada que não cita nenhuma linha, como `unaccent(text)`, é feita de novo para cada linha, e nenhum índice atende a uma
  condição com ela. Escreva esse `let` antes de `from`.
- Depois de um `group` sem nenhum `skip`, `take` ou `pick` entre ele e o `let`, ele é escrito onde é lido, então `new_id()`
  seria outro em cada lugar.
- Em uma query entre parênteses, um que é lido duas vezes ou mais, chama uma função sem `@pure` e não cita nenhuma linha é outro
  para cada uma das linhas dela e para cada linha das queries ao redor: dez clientes com cinco linhas cada têm cinquenta. Um
  que lê um grupo ao redor dela só por `count(g)` ou `any(g)` conta como um que não cita nenhuma linha.
- Um que cita uma linha, ou outro `let` que é calculado uma vez, não fica preso às outras linhas. Então uma função que dá um
  valor novo a cada vez pode dar o mesmo para várias linhas externas. O mesmo vale para um `let` que é lido uma única vez, para
  um que vem depois de um `group` nos parênteses sem nenhum `skip`, `take` ou `pick` entre eles, e para uma chamada sem `let`.

## Queries entre parênteses

Uma query entre parênteses lê uma coleção de uma linha (`c.orders`) ou uma entidade (`Order`). Ela pode ser um membro do resultado, com os seus
próprios `where`, `order by`, `skip`, `take` e `distinct`, lida na mesma ida ao banco:

<!-- example:uses customer_orders -->
```goql
query recent_orders() {
  from c in Customer
  order by c.id
  select {
    name = c.name
    recent = (from o in c.orders order by o.day descending take 3 select { o.id; o.day })
    codes = (from o in c.orders order by o.code select distinct o.code)
  }
}
```

Ela pode usar os nomes da query ao redor; o contrário não é possível. Ela seleciona membros (`{ o.id }` ou `{ n = value }`), um shape
(`o { id }`) ou um valor (`o.code`), e não aceita `when`. Com [`select one`](queries.md#uma-linha-no-máximo-select-one),
ela dá um objeto ou um valor que pode faltar, no lugar de uma lista. Uma coleção dentro de uma coleção não é suportada (`ORM037`).

Uma `List` é lida na ordem dela. Um `order by` da query vem primeiro e a ordem da lista desempata, então um `take` escolhe
as mesmas linhas todas as vezes; resultados `distinct` são ordenados só pelo que selecionam. Uma query entre parênteses sobre um `Map` dá uma
lista em nenhuma ordem declarada: só um shape dá um dicionário.

Queries entre parênteses e agregações se aninham em no máximo 8 níveis, um `let` é feito de outro em no máximo 32 níveis, e cláusulas vêm depois de uma página
ou de um `pick` no máximo 32 vezes.

## Uma lista a partir de várias queries

`also` coloca as linhas de uma query depois das de outra, e as cláusulas seguintes se aplicam a todas:

<!-- example:define payments goql
entity Account { id: Uuid @primary; }
entity Payment { id: Uuid @primary; account: Account; day: Date; amount: Decimal; }
entity Refund { id: Uuid @primary; account: Account; day: Date; amount: Decimal; reason: String?; }
-->
<!-- example:uses payments -->
```goql
query statement(account: Uuid) {
  from e in (
    from p in Payment
    where p.account.id == account
    select { p.day; p.amount; kind = "payment"; reason = null }
  ) also (
    from r in Refund
    where r.account.id == account
    select { r.day; r.amount; kind = "refund"; r.reason }
  )
  order by e.day descending
  take 20
  select e
}
```

É uma única instrução (`UNION ALL`), e a página é da lista inteira. Os parênteses são sempre escritos, também em volta de uma
única query: `from e in (from p in Payment select { p.id })`. Dentro deles, toda cláusula é só daquela query, `order
by` e `take` incluídos.

Com `order by` e `take` depois de `also`, o PostgreSQL pode ter de ler e ordenar todas as linhas que os filtros das queries
deixam, enquanto uma página de uma única query pode parar na sua última linha a partir de um índice. Para uma página sobre uma tabela grande, meça com
`EXPLAIN (ANALYZE)`. Onde ele ordenar todas, dê a cada query o mesmo `order by` e um `take` próprio, e mantenha os que vêm
depois do `also`: cada query pode então parar cedo, e só as linhas delas são postas em ordem. Para 20 de 20.500 linhas, isso
levou 0,2 ms em vez de 9 ms. Cada uma traz tantas linhas quanto a página, mais as que o `skip` pula, então passe a ela
`skip + take` como um parâmetro próprio:

<!-- example:uses payments -->
```goql
query statement_from(account: Uuid, passed: Int, size: Int, reach: Int) {
  from e in (
    from p in Payment
    where p.account.id == account
    order by p.day descending, p.id
    take reach
    select { p.id; p.day; p.amount; kind = "payment" }
  ) also (
    from r in Refund
    where r.account.id == account
    order by r.day descending, r.id
    take reach
    select { r.id; r.day; r.amount; kind = "refund" }
  )
  order by e.day descending, e.id, e.kind
  skip passed
  take size
  select e
}
```

Aqui `reach` é `passed + size`. É a mesma página só onde **não há duas linhas com o mesmo lugar na ordem**: aqui a chave
distingue dois pagamentos de um mesmo dia, e `kind` distingue um pagamento de um reembolso. Só com `order by e.day`, o
PostgreSQL pode trazer outras linhas do mesmo dia que não as da forma mais longa. Também não é a mesma onde uma cláusula
depois de `also` remove, repete ou agrupa linhas, como `where`, `join`, `distinct` ou `group` fazem. Onde as listas não
precisam ser uma só, escreva duas queries.

- **Linhas iguais permanecem.** `select distinct e` as remove.
- **Os membros são casados pelo nome**, nunca pela posição. Toda query seleciona os mesmos. O que falta a uma delas é
  escrito ali como `reason = null`, e é opcional na lista. Um membro opcional em uma query é opcional na
  lista (`ORM686`).
- **Os tipos são um só tipo**, ou números dos quais um se converte no outro: um `Int` e um `Decimal` são um `Decimal`.
- **Cada query seleciona valores com nome**: nenhuma linha inteira, nenhuma coleção de uma entidade, e, de uma referência, uma parte da
  chave dela, `account = p.account.id` (`ORM687`).

`select e` dá um record com todos os membros, na ordem da primeira query. `select { … }`, `join`, `let`, `where`,
`group`, `into` e `stream query` funcionam como sobre uma entidade, e uma query dentro de outra também:
`count(from e in (…) also (…))`. Policies, valores da sessão e `when` valem dentro de cada query, também
onde um nome dela é lido. Uma fonte une no máximo 64 queries, e as de uma unit são no máximo 256. As linhas não são de tabela nenhuma, então
não são bloqueadas (`ORM491`).

Um `let` antes de `from` pode dar um nome a cada query, e o SQL é o mesmo:

<!-- example:uses payments -->
```goql
query statement_page(account: Uuid) {
  let payments = (
    from p in Payment
    where p.account.id == account
    select { p.day; p.amount }
  )
  let refunds = (
    from r in Refund
    where r.account.id == account
    select { r.day; r.amount }
  )
  from e in payments also refunds
  order by e.day descending
  select e
}
```

`also` continua livre como nome.

## Agregações

`any`, `all`, `count`, `sum`, `average`, `min` e `max` são funções embutidas que recebem uma coleção (`count(c.orders)`), um `let`
de uma (`count(matching)`) ou uma query diretamente, sem parênteses internos (`sum(from o in c.orders select o.total)`), em qualquer
cláusula. `count` e `any` não precisam de `select` para contar ou testar linhas (escreva `select distinct` para contar valores distintos:
`count(from o in c.orders select distinct o.code)`; antes de um parêntese é a mesma palavra, `select distinct (o.code ?? "")`,
a menos que o schema declare uma `function distinct`, que `distinct(…)` então chama). `all` recebe uma query que seleciona um `Bool`; `sum`, `average`, `min` e
`max` recebem uma query que seleciona um valor (ou um `let` / coleção de valores de uma entidade com um). Um filtro através delas nunca
repete as linhas da query externa.

| Função | Tipo | Sem linhas |
|---|---|---|
| `any`, `all` | `Bool` | false, true |
| `count` | `Int` | 0 |
| `sum` | `Int` para `Byte`, `Short` e `Int`; senão, o tipo dos valores | 0 |
| `average` | `Double` para números inteiros; senão, o tipo dos valores | null |
| `min`, `max` | o tipo dos valores: números, textos, datas e horas | null |

A soma, o mínimo e o máximo de `Decimal` são exatos nos dois bancos, e uma média é arredondada para 12 casas, com o meio afastado de zero. Uma soma
que não cabe no seu tipo falha. Em uma coleção de valores armazenada em coluna, só `count(p.tags)` é suportado (`ORM613`).
Os sete nomes de agregação não são reservados (membros, aliases, parâmetros e bindings de `let` ainda podem usá-los), mas uma
`function` do schema não pode ter um desses nomes (`ORM614`). Argumentos inválidos, tipos de valor incompatíveis e agregações em
lugares não permitidos (`@check`, policies, `index(…, where:)`, `@default`, mutations) são `ORM610`–`ORM612`. Uma mutation
aceita `any(from …)` e `all(from …)` no `where` de um `update` e de um `delete`, e cada agregação sobre uma query no `set` de um
`update`; veja
[mutations](mutations.md#linhas-com-outras-e-sem-outras).

### Um membro de cada item

`sum`, `average`, `min` e `max` de um membro têm uma forma curta, `<collection>.each.<member>`. É a forma longa escrita
com menos palavras: o SQL, o tipo e o que ela dá sem linhas e para null são os mesmos.

| Forma curta | Forma longa |
|---|---|
| `sum(c.orders.each.total)` | `sum(from o in c.orders select o.total)` |
| `max(p.reviews.each.score)` | `max(from r in p.reviews select r.score)` |
| `sum(g.each.total)`, depois de `group … into g` | `sum(from o in g select o.total)` |

Use a forma curta para ler um membro de cada item. Escreva a forma longa para todo o resto: uma condição (`where`), um
cálculo para cada item (`o.price * o.quantity`), um caminho (`o.product.price`), um método ou `distinct`. Um cálculo sobre o
resultado não precisa de forma longa: `sum(c.orders.each.total) * 2`.

- A coleção é uma de uma linha (`c.orders`, também de records em tabela própria), um `let` que nomeia uma, ou um grupo; e não
  uma entidade (`ORM641`).
- Exatamente um membro vem depois de `each` (`ORM642`); `each` sozinho nunca significa todos eles (`ORM643`).
- Ele fica apenas nessas quatro funções (`ORM640`): `count(c.orders)` e `any(c.orders)` já são curtas.
- `each` continua livre como nome de um membro, um alias, um `let`, um parâmetro ou uma unit. Só uma chave de um grupo não pode tê-lo
  (`ORM644`), porque `g.` também dá as chaves.

## Agrupamento

`group <rows> by <key>, … into <name>` agrupa linhas por uma ou mais chaves e liga as linhas agrupadas a `<name>`. Ele é compilado
em uma única instrução SQL usando `GROUP BY`, `HAVING`, `FILTER (WHERE …)` e `COUNT(DISTINCT …) FILTER (WHERE …)`, tanto no
PostgreSQL quanto no SQLite.

<!-- example:goql
entity Shop {
  id: Int @primary
  name: String
}

entity Customer {
  id: Int @primary
  name: String
}

entity Currency {
  code: String @primary
  rate: Decimal
}

entity Order {
  id: Int @primary
  shop: Shop
  customer: Customer
  currency: Currency
  status: String
  total: Decimal
  day: Date
}

entity Delivery {
  id: Int @primary
  order: Order
  carrier: String?
}
-->
```goql
query sales_by_shop(since: Date) {
  from o in Order
  where o.day >= since
  group o by shop = o.shop into g
  let revenue = sum(from x in g select x.total)
  where count(g) > 10
  order by revenue descending
  select {
    g.shop
    revenue
    orders = count(g)
    paid = count(from x in g where x.status == "paid")
    buyers = count(from x in g where x.status == "paid" select distinct x.customer)
  }
}

query weighted_by_shop() {
  from o in Order
  join c in o.currency
  let net = o.total * c.rate
  group { o.total; c.rate; net } by shop = o.shop.name into g
  order by g.shop
  select {
    g.shop
    weighted = sum(from x in g select x.net)
  }
}

query deliveries_by_shop() {
  from o in Order
  left join d in Delivery on d.order.id == o.id
  group { order_id = o.id; delivery_id = d?.id; carrier = d?.carrier } by o.shop into g
  order by g.shop
  select {
    g.shop
    orders = count(from x in g select distinct x.order_id)
    delivered = count(from x in g where x.delivery_id is not null)
    carriers = count(from x in g where x.delivery_id is not null && x.carrier is not null select distinct x.carrier)
  }
}
```

- **Posição e chaves.** `group` aparece no máximo uma vez em uma query, depois de `from`, `join`/`left join` e dos `where`/`let`
  anteriores ao grupo, e antes de `order by`, `skip`, `take` e `select` (`ORM615`). Uma chave é `name = expr` ou um caminho que toma o
  nome do seu último membro (`by o.shop, o.status` dá `g.shop` e `g.status`); nomes de chave duplicados são `ORM615`. Uma referência
  para um agrupa pela sua chave de entidade tipada (`g.shop` projeta `ShopKey`, compara com chaves do mesmo tipo e expõe
  partes da chave como `g.shop.id`); para agrupar por um membro do alvo, escreva `by shop = o.shop.name`. Uma chave `null` forma
  o seu próprio grupo. `Decimal`, `DateTime` e texto agrupam de forma idêntica no PostgreSQL e no SQLite (inclusive valores `Decimal` que
  diferem só na escala). Tipos que não podem ser comparados (`Json`, `JsonText`, coleções) não podem ser chaves (`ORM616`).
- **Escopo e `HAVING`.** `into g` encerra os aliases de linha e os bindings de `let` anteriores ao grupo (`ORM617` se lidos depois dele). Um `where`
  antes de `group` filtra linhas (`WHERE`); um `where` depois de `into g` filtra grupos (`HAVING`) — não existe a palavra-chave `having`.
  Depois de `into g`, `where`, `let`, `order by`, `skip`, `take`, `select { … }` e `select distinct { … }` se aplicam aos grupos.
- **Agregações sobre `g`.** `g` contém as linhas agrupadas e expõe as chaves como `g.<key>`. Passe `g` às funções de agregação:
  `count(g)`, `any(g)`, `sum(from x in g select x.total)` (ou `sum(g.each.total)`), `all(from x in g select …)`,
  `count(from x in g where …)` e `count(from x in g where … select distinct …)`. Uma query sobre `g` permite apenas `where` e
  `select` (e `select distinct` dentro de `count`); `join`, `let`, `order by`, `skip`, `take` e queries aninhadas são recusados
  (`ORM618`), assim como selecionar `g` ou uma query sobre `g` como coleção de resultado (`ORM617`). Agregar uma linha sem `group` ou
  escrever `sum(g.total)` é `ORM619`.
- **O nome depois de `from`.** `from x in g` dá à linha agrupada um nome novo, ou o que ela tinha: `from o in g` depois de `group o`. O
  nome de outra fonte ou de um `let` anterior ao grupo é recusado (`ORM617`), porque `g` não contém as linhas dela; depois de
  `group { … }`, todo nome anterior também é.
- **Vários aliases e `let` antes do grupo.** `group o` mantém um alias de linha; `group { o.total; c.rate; net }` nomeia os membros
  mantidos de joins ou de bindings de `let` anteriores ao grupo, para que `from x in g` leia `x.total`, `x.rate` e `x.net` (uma referência
  para um que é mantida contém o valor da sua chave tipada; inclua `shop_id = o.shop.id` se uma parte escalar for necessária dentro de `from x in g`).
  Com um `left join`, os membros sem correspondência são `null` e filtrados com `where x.delivery_id is not null`.
- **Composição.** `group` funciona dentro de subqueries entre parênteses (como `count(from o in Order group o by o.shop into g)`
  ou um membro de coleção em `select`), com `stream query`, `into`, filtros `when` opcionais, policies e valores da sessão.
  `group` e `by` continuam sendo nomes não reservados. Locks de linha não são permitidos com `group` (`ORM491`).

## Vários resultados sem `from`

Uma query que precisa de vários resultados de uma vez, ou de uma única agregação sobre uma tabela, não tem `from` principal. Tudo é avaliado em
uma única instrução e uma única ida ao banco, e sempre dá uma linha: o método gerado retorna `ValueTask<{Unit}Result>` (ou
`ValueTask<T>` quando seleciona um único valor), e não `IAsyncEnumerable`.

**Um snapshot.** Todos os resultados são lidos do mesmo snapshot do banco, no PostgreSQL em qualquer nível de isolamento e no
SQLite, sem transação para abrir: o total conta as linhas das quais a página foi tirada, não importa o que outros confirmem nesse meio-tempo.
Duas chamadas são duas instruções, e podem ver dados diferentes. A exceção é o que uma função declarada lê por conta própria: no
PostgreSQL, uma função `VOLATILE`, que é o padrão do `CREATE FUNCTION`, tira um snapshot novo para as suas próprias queries em
`read committed`. Declare como `STABLE` uma que só lê.

<!-- example:uses customer_orders -->
```goql
query orders_page(customer: Uuid, offset: Int, status: String? = null) {
  let matching = (
    from o in Order
    where o.customer.id == customer
    where o.status == status when status
    select { o.id; o.total; o.day; o.open }
  )
  select {
    items = (
      from m in matching
      order by m.day descending
      skip offset
      take 20
      select { m.id; m.total }
    )
    total = count(matching)
    has_open = any(from m in matching where m.open)
  }
}

query order_count(customer: Uuid) {
  select count(from o in Order where o.customer.id == customer)
}
```

- **Escreva um filtro uma vez.** O `let` nomeia as linhas que casam, e cada resultado as lê: a página e o total não podem discordar.
  Uma query que outras leem como fonte nomeia os membros que dá (`select { o.id; o.total }`), e são esses os que
  o `m` tem; selecionar a linha (`select o`) é `ORM687`.
- Cada valor selecionado pode ser uma query entre parênteses (uma coleção ou uma agregação), uma chamada de uma função declarada, um parâmetro,
  um `let` definido antes do `select`, `session.name`, `now()` ou uma expressão sobre eles.
- Agregações sem linhas seguem as regras acima: `count` é `0`, `any` é `false`, `all` é `true`, `sum` é `0`, e
  `average`, `min` e `max` são `null`.
- `into` funciona no `select { … }` de nível superior e em qualquer shape aninhado ou query entre parênteses; `into` em um
  `select` de um único valor é `ORM059`.
- [Filtros opcionais](queries.md#filtros-opcionais) (`when` e `or where`) funcionam dentro das queries entre parênteses, como nas de qualquer
  query, e `group`, `session.x` e `postgres::policy` também.
- Cláusulas de linha no nível superior (`where`, `join`, `order by`, `skip`, `take`, locks de linha), `select distinct` e um
  `select { }` vazio são recusados (`ORM375`).

## Locks de linha

### Reivindicando linhas de uma fila em um só comando

Quando um worker só precisa reivindicar linhas e marcá-las como pegas, um `update` faz isso em uma única instrução — sem uma query separada e sem
transação explícita:

<!-- example:goql
entity Job {
  id: Long @primary;
  status: String;
  run_at: DateTime;
  worker: String?;
}
-->
```goql
mutation claim_jobs(count: Int, worker: String) {
  update Job j
  where j.status == "ready"
  order by j.run_at
  take count
  skip locked
  set {
    j.status = "running"
    j.worker = worker
  }
  returning j
}
```

Depois de `where`, um `update` aceita `order by`, `take` e `skip locked`, cada um no máximo uma vez e nessa ordem, antes de `set { … }`:

- **`take` é obrigatório** para `order by` e `skip locked`; `skip <n>` é recusado (`ORM650`). `delete` não aceita essas
  cláusulas (`ORM650`). `take` aceita o mesmo literal inteiro não negativo ou parâmetro que em uma query (um parâmetro negativo lança
  `ArgumentOutOfRangeException` antes de qualquer coisa ser enviada). As palavras `order`, `by`, `take`, `skip` e `locked` continuam livres como nomes.
- **Tipo de retorno.** Sem `returning`, o método retorna `ValueTask<int>` (linhas atualizadas), como qualquer `update`. Com `returning`,
  retorna `ValueTask<IReadOnlyList<T>>` — também para `take 1` — vazia quando nada casou. A ordem da lista retornada não é
  prometida. `take 1` com `returning one` dá a linha ou `null`.
- **O que o PostgreSQL faz.** O Goodb seleciona as chaves primárias das linhas escolhidas em uma CTE `WITH … AS MATERIALIZED` com
  `FOR UPDATE` (e `SKIP LOCKED` quando escrito) e junta o `UPDATE` de volta pela chave primária completa, então o PostgreSQL nunca atualiza
  mais do que `take` linhas. Nenhuma transação é necessária. Sem `skip locked`, a instrução espera por uma linha retida por outra
  transação; o PostgreSQL então reavalia o `where` naquela linha, e uma que não casa mais é deixada de fora em favor da próxima que
  casa. As linhas são ordenadas antes de serem bloqueadas, então uma linha cujo valor de `order by` mudou enquanto a instrução esperava mantém
  o lugar que tinha. As linhas são escolhidas sob as policies de row-level security da tabela (exigindo tanto `SELECT` quanto
  `UPDATE`), e os membros `@concurrency` são incrementados como em qualquer `update`.
- **SQLite.** `take` (com ou sem `order by`) funciona em uma única instrução. `skip locked` lança `NotSupportedException` em uma
  sessão SQLite antes de qualquer coisa ser enviada, e é um erro de build (`ORM654`) só onde `GoodbDatabases` é apenas `Sqlite`.
- **Não com** `matched by … else insert` (`ORM651`), uma atribuição a uma coleção com `table:` (`ORM652`) ou uma entidade
  sem chave primária (`ORM653`). Dentro de um binding de `with`, um `update` limitado sem `returning` liga a sua contagem `Int`; com
  `returning`, ele retorna uma lista e não pode ser ligado (`ORM045`), e com `take 1` e `returning one` liga esse valor.

### Locks de linha em uma query (`lock`)

Quando o seu código precisa inspecionar ou trabalhar nas linhas bloqueadas **entre** lê-las e gravá-las dentro de uma transação, bloqueie as
linhas em uma query. Só no PostgreSQL.

<!-- example:goql
entity Owner {
  id: Long @primary;
}
entity Job {
  id: Long @primary;
  taken_on: DateTime?;
  owner: Owner;
}
-->
```goql
query take_jobs(count: Int) {
  from j in Job
  where j.taken_on is null
  order by j.id
  take count
  lock j to update skip locked
  lock j.owner to keep skip locked
  select j
}
```

Cada linha `lock` bloqueia uma linha da tabela e diz para que ela serve. Elas ficam depois de `take` e antes de `select`, e cada uma
termina com nada, `skip locked` ou `nowait`. As palavras delas não são reservadas: uma linha, um membro ou um parâmetro pode se chamar
`lock` ou `keep`.

| Você vai | Escreva | Enquanto isso, outra transação | No PostgreSQL |
| --- | --- | --- | --- |
| Excluir a linha, ou mudar a chave dela | `to delete` | Não pode bloqueá-la nem gravá-la, nem inserir uma linha que a referencia. | `FOR UPDATE` |
| Atualizar a linha | `to update` | Não pode gravá-la, mas insere linhas que a referenciam. | `FOR NO KEY UPDATE` |
| Lê-la, e que ela fique como está | `to read` | Também a lê com `to read` ou `to keep`, e não pode gravá-la. | `FOR SHARE` |
| Fazer com que ela permaneça, com a chave | `to keep` | Atualiza as demais colunas dela, e não pode excluí-la. | `FOR KEY SHARE` |

Use o mais fraco que faz o trabalho. `to delete` em uma fila faz esperar todo insert que referencia um job e, em uma linha que muitas
outras referenciam, como um dono, deixa rodar um worker por vez. Uma leitura simples não bloqueia nada e não espera por nenhum deles.

**Quais linhas.** O alias do `from` ou de um `join`, ou um caminho de referências a partir de um deles, como `j.owner` ou `j.owner.team`.
A linha de um caminho entra em um join só, também onde a query a lê. O que nenhum `lock` nomeia não é bloqueado: nem o que
navegações, joins e coleções leem, nem a linha do `from`. Estes são recusados (`ORM493`):

- A linha de um `left join` e uma referência opcional, que podem faltar. Bloqueie essa linha em uma query própria.
- Uma linha bloqueada duas vezes, também quando um `lock` a nomeia pelo alias e o outro por um caminho.

Com `take` e coleções, as linhas da página são bloqueadas.

**Linhas escolhidas por outras linhas.** `any(…)` e `all(…)`, e o `!` deles, podem ficar no `where` de uma query que bloqueia,
sobre uma entidade ou uma coleção, um dentro do outro, e com um parâmetro de lista lido por `in`. Eles são o `EXISTS` de
qualquer query, e **só as linhas que um `lock` nomeia são bloqueadas, não as que `any` e `all` olham**:

<!-- example:goql
entity Job {
  id: Long @primary;
}
entity Attempt {
  id: Long @primary;
  job: Job;
}
-->
```goql
query stale_jobs(count: Int) {
  from j in Job
  where !any(from a in Attempt where a.job.id == j.id)
  order by j.id
  take count
  lock j to update skip locked
  select j
}
```

Outra transação pode gravar as linhas de `Attempt` enquanto os jobs estão retidos. Quando a regra precisa valer contra isso,
bloqueie uma linha que quem as grava também bloqueie, ou use o nível de isolamento `serializable`.

**Vários locks são mais caminhos para um deadlock.** Duas transações que bloqueiam as mesmas linhas em outra ordem esperam uma pela outra, e
o PostgreSQL encerra uma delas (`40P01`). Bloqueie na mesma ordem em todo lugar, com o mesmo `order by`, ou escreva `skip locked` ou
`nowait`, que não esperam. Para cada linha do resultado, os locks são feitos na ordem em que estão escritos: quando um deles pula a
linha com `skip locked`, o que os anteriores bloquearam continua bloqueado até o fim da transação.

**É necessária uma transação.** Fora de uma, o lock acabaria junto com a instrução, então o método lança
`InvalidOperationException` antes de qualquer coisa ser enviada. O mesmo faz uma stream lida depois que a transação dela terminou. Uma
transação que foi dada à sessão junto com a conexão dela também conta.

```csharp
await using var transaction = await session.BeginTransactionAsync();

foreach (var job in await session.TakeJobs(10))
{
    // … mark it as taken, in the same transaction
}

await transaction.CommitAsync();
```

**O que o PostgreSQL faz.**

- Sem `skip locked` ou `nowait`, a query espera a transação que retém uma linha.
- Depois dessa espera, em `read committed`, ela lê a linha bloqueada **de novo** e verifica o `where` nos valores novos, mas
  **não** lê de novo as linhas que `any` e `all` olham: o que foi confirmado nelas enquanto a query esperava, como uma linha
  incluída ou excluída, não é visto.
- `nowait` falha com a `PostgresException` do driver, `SqlState` `55P03`, e a transação só pode sofrer rollback.
- `skip locked` deixa de fora as linhas que outros retêm, então dá uma visão incompleta da tabela **de propósito**: use-o para uma
  fila, não para um relatório.
- Em `read committed`, uma query com `order by` e um lock pode retornar linhas fora de ordem: ela as ordena, depois espera por um lock
  e lê a linha como ela está nesse momento.
- Uma coleção lida ao lado de uma linha bloqueada é lida como estava no início da instrução.
- A role precisa do privilégio `UPDATE` e, com row level security, as linhas também precisam passar pelas policies de `update`; as
  demais não são retornadas. `to read` e `to keep` pedem o mesmo.

**O SQLite** não tem lock de linha: o método lança `NotSupportedException` ali. Um projeto cujo `GoodbDatabases` é apenas
`Sqlite` não compila (`ORM494`). Os pacotes que ele referencia não contam.

**Não com** `select distinct`, `group`, uma agregação (`count`, `sum`, `average`, `min`, `max`; também `any` e `all` fora
do `where`, como em `select`, `order by`, `let` ou no `on` de um `join`), `skip` (o PostgreSQL também
bloquearia as linhas que ele pula), uma cláusula depois de `take` (todos `ORM491`), uma query entre parênteses ou uma mutation
(`ORM492`). Quantos valores uma [coluna contém](references-and-collections.md#coleções-de-valores) (`count(j.tags)`) não é uma agregação, e pode ser perguntado.
