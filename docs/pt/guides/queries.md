# Queries

Os arquivos de units do GoodbQL usam a extensão `.goql` e contêm units de leitura `query` e units de escrita `mutation`. A gramática usa aliases explícitos, membros qualificados pelo alias, blocos delimitados por chaves e operadores no estilo de C#/TypeScript. Um parâmetro é escrito só com o nome, tanto onde é declarado quanto onde é usado; `@` pertence às annotations do schema e não é usado em uma unit (`ORM060`).

Este guia trata da leitura de dados com `query` e `stream query`: aliases, parâmetros, projeções, predicados, aritmética, operações com texto, ordenação, filtros opcionais e paginação.

## Query

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String @unique;
  name: String;
  created_at: DateTime;
}
-->

<!-- example:define post goql
entity Post {
  id: Uuid @primary;
  title: String;
  summary: String?;
  status: String;
  deleted_at: DateTime?;
  author: User;
}
-->

<!-- example:define order goql
entity Customer {
  id: Uuid @primary;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  total: Decimal;
  placed_at: DateTime;
  due: Date;
  day: Date;
  open: Bool;
}
-->

<!-- example:uses user -->
```goql
query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

Uma query é `from`, depois cláusulas, depois `select`:

```text
from -> (where | let | join | left join | group | order by | skip | take | pick)* -> select [distinct | one]
```

As cláusulas se aplicam na ordem em que são escritas. Uma cláusula depois de `skip` ou `take` se aplica às linhas da página, que mantêm a ordem
delas como critério de desempate:

<!-- example:uses order -->
```goql
query cheapest_of_the_biggest() {
  from o in Order
  order by o.total descending
  take 10
  order by o.total
  select o
}
```

`skip` vem antes de `take`, e nenhum dos dois se repete sem outra cláusula no meio (`ORM025`).

Membros são sempre lidos pelo alias, como em `u.email`. Veja [Nomes](#nomes).

## Nomes

Um membro tem o alias da entidade na frente (`p.name`), então um nome solto em uma expressão nunca é um membro. Ele é um parâmetro, um
binding de `with` ou um nome que uma cláusula introduz.

<!-- example:goql
entity Product {
  id: Int @primary;
  name: String;
}
-->
```goql
query search(ids: List<Int>, page: Int, name: String? = null) {
  from p in Product
  where p.name == name when name
  where p.id in ids
  order by p.id
  skip page take 20
  select p
}
```

- **Um nome, uma coisa.** Um parâmetro e um alias, um parâmetro e um binding de `with`, ou um binding e um alias não podem ter o mesmo nome
  (`ORM064`, que cita os dois). Um escopo interno não esconde um nome externo. O comando entre os parênteses de um binding de `with` é um escopo
  próprio, que vê os parâmetros e os bindings anteriores a ele, então dois bindings podem usar o mesmo alias dentro dos seus parênteses.
- **Nomes desconhecidos.** Um nome solto que não é nenhum desses é um erro de build que sugere o nome mais próximo no escopo (`ORM012`), ou
  `p.name` quando a entidade no escopo tem esse membro (`ORM024`).
- **Palavras da linguagem** como `order`, `by`, `from`, `skip`, `take` ou `when` podem dar nome a um parâmetro: a posição decide, como em
  `skip skip take take` ou `x.order = order`. `true`, `false`, `null` e `not` não podem, nem `std`, `session` e `pg`
  (`ORM064`).

### Um alias esquecido

`where id == id` compararia um parâmetro com ele mesmo e, em um `delete`, removeria todas as linhas. O build falha:

- uma comparação de uma expressão com ela mesma é um erro em qualquer lugar, inclusive `p.id == p.id` e `contains(s, s)` (`ORM070`);
- cada condição ligada por `&&` no topo de um `where` precisa ler um membro, então `id == 1` e `all` sozinhos são erros que sugerem o
  alias (`ORM071`). Dentro de `||`, uma condição sem membro é válida, como em `all || p.owner == owner`, e também um teste que
  [mostra que um parâmetro está lá](#onde-uma-condição-pergunta-antes) para uma condição depois dele, como em `owner is not null && p.owner == owner`;
- em um cálculo atribuído a um membro, um nome solto igual ao desse membro é um erro quando o cálculo não lê o próprio
  membro (`ORM072`): em `p.total = total + amount`, escreva `p.total` para o membro, ou dê outro nome ao parâmetro.
  `p.total = total`, `p.total = p.total + total` e `p.total += total` são válidos. Em um `insert` nenhum membro pode ser lido, então o
  parâmetro precisa de outro nome.

As condições de um `check` do schema citam membros sem alias e não têm parâmetros; essas regras não se aplicam a elas.

## Parâmetros

O método gerado declara os parâmetros na ordem da unit, por isso todo parâmetro sem default vem antes dos que têm um
(`ORM063`). `List<T>` declara uma lista, que vira um `IReadOnlyList<T>`. Um parâmetro não pode começar com `__`
(`ORM117`) nem ser declarado duas vezes (`ORM130`).

Duas marcas dizem duas coisas. `?` diz que o valor pode estar ausente, como em um membro. `=` diz o que o parâmetro é quando o chamador
o omite:

<!-- example:uses user, post -->
```goql
query posts_with(status: String?, title: String? = null, size: Int = 20) {
  from p in Post
  where p.status == status when status
  where p.title == title when title
  order by p.id
  take size
  select p
}
```

```csharp
PostsWith(string? status, string? title = null, int size = 20, CancellationToken cancellationToken = default)
```

- `= null` precisa do `?`. `Int? = 20` é permitido, e também aceita `null`.
- Qualquer outro default é um número, um texto, `true` ou `false`, do tipo do parâmetro. Datas, `Uuid`, `Json`, `Bytes`, a
  chave de uma entidade e um tipo seu aceitam apenas `null`. Um valor que o C# não consegue representar naquele tipo é `ORM001`.
- Uma lista de valores só pode estar ausente como `List<Int>? = null`, para um filtro que é deixado de fora. Nenhuma outra coleção de valores pode
  (`ORM333`).
- Um parâmetro de uma mutation não tem default (`ORM062`). Veja [gravando um valor ausente](mutations.md#gravando-um-valor-ausente).

## Parâmetros comparados com valores

Um parâmetro tem um tipo que se compara com aquilo que encontra, no `where` e em qualquer outro lugar onde uma expressão é escrita, ou a
unit é `ORM058` (`ORM048` para um `DateTime` com um `LocalDateTime`): o próprio tipo do membro, dois números ou dois textos.
Como no C#, um `Decimal` não é comparado com um `Float` nem com um `Double`. Um parâmetro `Json` ou `JsonText` também se compara com um
membro `String` ou `Char`, e um `String` que contém um documento JSON, com um membro `Json`; um `Char` não. Isso é mais amplo
do que o que uma atribuição aceita: `a.count == x` aceita um `Long` para um `Int`.

## Query de projeção

<!-- example:uses user -->
```goql
query user_contacts(since: DateTime) {
  from u in User
  where u.created_at >= since
  order by u.email ascending
  select {
    u.id
    u.email
  }
}
```

`select u` retorna entidades completas. `select { ... }` retorna um tipo de projeção gerado, distinto, com exatamente os membros selecionados.

## Predicados

Da ligação mais forte para a mais fraca: `.member` e `in zone`; `!` e `-` unário; `*` `/` `%`; `+` `-`; comparação (com `in`, `is` e
`like`, que não se encadeiam); `&&`; `||`; `??`; `c ? a : b`. Parênteses agrupam.

O tamanho de uma expressão é limitado, para que o compilador e os dois bancos consigam executá-la, igualmente em `where`, `select`, atribuições,
`order by` e `check` (`ORM001`):

- parênteses, `!`, sinais, `??`, `?:` e os argumentos de uma função se aninham em no máximo 128 níveis;
- uma cadeia como `a && b && c`, `a + b + c` forma uma expressão com no máximo 512 níveis de profundidade, ou seja, cerca de 500
  operações em sequência. Uma lista de valores mais longa é escrita como `x in [...]` ou passada como um parâmetro de lista.

Os limites são os de uma expressão. Cláusulas `where` repetidas são unidas por `AND` e não são contadas juntas, e o SQLite
recusa uma instrução cujas condições passem de 1000 níveis de profundidade.

| Forma | Significado |
| --- | --- |
| `==` `!=` `<` `<=` `>` `>=` | Comparação de membros, parâmetros e literais de tipos compatíveis. |
| `a && b`, `a \|\| b`, `!(a)` | Lógica. `!` se aplica a um membro booleano, a uma chamada que retorna `Bool` ou a parênteses. |
| `x is null`, `x is not null` | Se um valor está ausente. `== null` é um erro. |
| `x in [1, 2]`, `x not in ids` | Pertinência em uma lista literal ou em um parâmetro de lista. |
| `"text"`, `42`, `1.5`, `true` | Literais. Texto aceita `\"`, `\\`, `\n`, `\r` e `\t`. |
| `at in zone "UTC"`, `at in zone tz` | [O que os relógios de um fuso horário mostram](#o-dia-de-um-instante) em um `DateTime`, um `LocalDateTime`. |
| `datetime(day, "00:00", tz)` | [O instante de uma data e de uma hora de um lugar](#o-instante-de-uma-data-e-de-uma-hora), um `DateTime`. |
| `now()` | [O instante pelo relógio do banco](#now), um `DateTime`. |

`where` pode ser repetido, e toda cláusula se aplica:

<!-- example:uses user, post -->
```goql
query posts_to_review(author: String) {
  from p in Post
  where p.status == "draft" || p.status == "review"
  where p.author.email == author && p.deleted_at is null
  select p
}
```

Comparações com um valor ausente seguem o SQL: `p.status != "draft"` não retorna uma linha sem status. Isso difere do C#.

Uma condição pode navegar por referências, como em `p.author.email`. Uma referência ausente em uma linha não descarta a linha quando
outro lado de um `||` casa.

`in` envia um parâmetro de lista como um único valor, então a instrução é a mesma para qualquer número de itens. Uma lista vazia não casa com nada, e
`not in` com uma lista vazia casa com tudo.

### Literais de `Uuid`, datas, horas e JSON

Um texto é um `Uuid`, uma data, uma hora ou um documento JSON quando o outro lado de uma comparação, ou o membro em que ele é armazenado, tem esse tipo:

<!-- example:uses order -->
```goql
query recent_orders() {
  from o in Order
  where o.placed_at >= "2024-03-01T00:00:00-03:00" && o.due in ["2024-03-05", "2024-03-06"]
  where o.customer.id != "0f8fad5b-d9cb-469f-a165-70867728950e"
  select o
}
```

| Tipo | Escrito como | Outro texto |
| --- | --- | --- |
| `Uuid` | 32 dígitos hexadecimais, em maiúsculas ou minúsculas, com ou sem hifens ou chaves: `"0f8fad5b-d9cb-469f-a165-70867728950e"` | `ORM270` |
| `DateTime` | ISO 8601 **com** offset: `"2024-01-31T13:45:00Z"`, `"2024-01-31 10:45:00.5-03:00"` | `ORM271` |
| `LocalDateTime` | ISO 8601 **sem** offset: `"2024-01-31T13:45:00"` | `ORM272` |
| `Date` | `"yyyy-MM-dd"` | `ORM273` |
| `Time` | `"HH:mm"` ou `"HH:mm:ss"`, com até sete casas decimais | `ORM274` |
| `Json`, `JsonText` | Um documento JSON, com `\"` antes de cada aspa dele: `"{\"name\": \"Ada\"}"` | `ORM290` |

O texto é verificado quando o projeto é compilado, e um scalar próprio aceita os literais do seu tipo. O valor é ligado como seria um
parâmetro do tipo, então ele encontra as linhas que um parâmetro gravou e vice-versa, nos dois bancos. A fração de um
segundo é mantida até o microssegundo, e um `DateTime` é o instante que ele diz, seja qual for o offset.

Isso funciona em toda comparação (`==`, `!=`, `<`, `<=`, `>`, `>=`, `in`, `not in`), em `c ? a : b` e `??`, e nos valores de
`insert` e `update`. Um `JsonText` não tem comparação, então um texto comparado com um é `ORM041`, diga o que disser.

Um documento JSON é qualquer valor JSON, como `"[1, 2]"`, `"true"` ou `"\"text\""`. As barras invertidas dele são antes as do GoodbQL: o
escape JSON `\n` é escrito `\\n`. Um `Json` recusa o que o `jsonb` não consegue guardar: `\u0000`, metade de um par substituto e um número com mais de 131072
dígitos antes do ponto ou 16383 depois dele, depois que o expoente tiver deslocado o ponto (`1e131072`, `1e-16384`). Um zero não tem
dígitos antes do ponto, então `0e1000000` é aceito; as casas decimais dele contam, e nenhum expoente passa de 1073741823. Um
`JsonText` guarda qualquer número. Um `Json` é comparado
como um parâmetro com o mesmo texto é: o PostgreSQL compara documentos, então a ordem das chaves e os espaços não contam, e o
SQLite compara os textos.

Um valor que um `insert` ou um `update` atribui diretamente, sem cálculo, é recusado com os códigos do
[schema](schema-basics.md): `ORM046` para um `DateTime`, `ORM050` para um `LocalDateTime`, `ORM058` para os demais, inclusive um documento JSON. Dois literais
comparados um com o outro são textos.

### `now()`

`now()` é o instante pelo relógio do banco, comparado e calculado como um `DateTime`:

<!-- example:goql
entity Session {
  id: Uuid @primary;
  expires_at: DateTime;
  closed_at: DateTime?;
}
-->
```goql
query expired_sessions() {
  from s in Session
  where s.expires_at < now()
  select s
}

mutation close_expired() {
  update Session s
  where s.expires_at < now()
  set { s.closed_at = now() }
}
```

Ele vai onde um `DateTime` vai: no `where`, em um valor calculado como `s.closed_at ?? now()` e em uma atribuição. Uma
atribuição de `now()` sozinho também aceita um `String`, como diz [valores que o schema preenche](types-and-constraints.md#datetime). Ele
não é um `LocalDateTime` (`ORM048`), `Date` nem `Time`, não aceita aritmética, e um `@check` não o lê: o SQLite não aceita
relógio em uma constraint. Como qualquer condição, uma delas precisa ler um membro da linha (`ORM071`).

Os dois bancos concordam dentro de uma instrução, e não dentro de uma transação:

| Dois `now()` em | PostgreSQL | SQLite |
| --- | --- | --- |
| Uma instrução, em todas as linhas | O mesmo instante | O mesmo instante |
| Duas instruções de uma transação, como os comandos de um bloco [`atomic`](sessions-and-transactions.md#tudo-ou-nada-atomic) | O mesmo instante: aquele em que a transação começou | Cada instrução lê o relógio de novo |
| Duas transações | Cada uma tem o seu | Cada uma tem o seu |

Assim, no PostgreSQL, dentro de uma transação longa, `now()` fica para trás: uma linha gravada com um horário posterior da
aplicação, ou que outros confirmaram desde que a transação começou, pode estar depois dele. O relógio do SQLite para no milissegundo,
enquanto um `DateTime` guarda microssegundos, então um valor gravado menos de um milissegundo antes também pode estar depois de `now()`.
Não dependa de `==` com `now()`.

O relógio é o do banco: a máquina do servidor no PostgreSQL, o próprio processo no SQLite. O fuso horário
da sessão não muda nada, porque um `DateTime` é um instante.

### O dia de um instante

Um `DateTime` é um instante, que é um dia em São Paulo e o dia seguinte em Tóquio. `in zone` diz onde, e dá o
`LocalDateTime` que os relógios daquele lugar mostram:

<!-- example:goql
entity Sale {
  id: Uuid @primary;
  sold_at: DateTime;
  amount: Decimal;
}
-->
```goql
query sales_by_day(tz: String) {
  from s in Sale
  let local = s.sold_at in zone tz
  group s by day = local.date into g
  order by g.day
  select { g.day; total = sum(from s in g select s.amount) }
}

query sales_by_month() {
  from s in Sale
  let local = s.sold_at in zone "America/Sao_Paulo"
  group s by local.year, local.month into g
  order by g.year, g.month
  select { g.year; g.month; total = sum(from s in g select s.amount) }
}
```

| Tipo | Membros |
| --- | --- |
| `LocalDateTime` | `date` (um `Date`), `time` (um `Time`), `year`, `month`, `day` e `hour` (cada um um `Int`) |
| `Date` | `year`, `month` e `day` (cada um um `Int`) |
| `DateTime` | Nenhum: `s.sold_at.date` é `ORM678`. Nenhum fuso é presumido, nem UTC nem o do servidor. |

- O fuso é um literal, um parâmetro, um membro (`s.shop.tz`) ou um valor da sessão (`session.tz`). É um nome da IANA,
  como `America/Sao_Paulo` ou `UTC`, e não uma abreviação (`BRT`), um offset (`-03:00`) nem um arquivo sob
  `posix/` ou `right/`.
- Uma constante que não nomeia fuso nenhum, escrita depois de `in zone` ou no `let` que é nomeado ali, é um erro de build (`ORM677`).
  Um valor que não nomeia nenhum é recusado quando é usado, nos dois bancos, para que um offset nunca seja lido com o sinal
  ao contrário, como o PostgreSQL leria `-03:00`.
- `TimeZoneNotFoundException` vem antes de qualquer coisa ser enviada quando o fuso é um parâmetro ou um valor da sessão,
  inclusive através de um `let`. Ela julga o formato do nome: um offset (`-03:00`), um texto POSIX (`XYZ+3`) ou uma
  abreviação (`BRT`). `Etc/GMT+3` e `UTC` são nomes da IANA. O fuso de um filtro desligado (`when`) não é julgado.
- Qualquer outro fuso também é recusado, no mais tardar pela instrução que o usa: uma coluna, uma expressão (`s.shop.tz ?? tz`)
  ou o que um `with` retorna. O mesmo vale para um nome que parece certo e que o banco não conhece (`America/Nowhere`),
  venha de onde vier. As instruções anteriores podem já ter rodado: escreva `atomic` onde nenhuma delas pode permanecer.
- Escreva um nome como a IANA escreve. Outra combinação de maiúsculas e minúsculas (`america/sao_paulo`) é aceita por um banco ou máquina e recusada por
  outro.
- Um membro do resultado é lido entre parênteses, `(s.sold_at in zone tz).date`, ou através de um `let`.
- Onde o instante ou o fuso está ausente, o resultado também está, e um membro de um valor ausente está ausente.
- Um `check`, uma policy e um índice não aceitam `in zone` nem esses membros.
- Um parâmetro de lista pode se chamar `zone`: `s.id in zone` continua procurando nele.

**De onde vêm as regras dos fusos.** No PostgreSQL, do servidor. No SQLite, da máquina que roda a
aplicação, por `TimeZoneInfo`. Uma imagem sem `tzdata`, como muitas das pequenas, não conhece fuso nenhum além de `UTC`, e a instrução
falha: instale o pacote. Duas máquinas com versões diferentes dessas regras podem dar dias diferentes onde um país
mudou as suas. Nos anos anteriores à hora padrão, quando o offset de um lugar tinha segundos, o PostgreSQL os conta e o
`TimeZoneInfo` os deixa de fora.

`DateTime.MinValue` e `DateTime.MaxValue` são `-infinity` e `infinity` no PostgreSQL. Esses têm um `date`, mas ler
outro membro deles falha ou não dá valor ali.

**Um filtro pelo dia usa o índice do instante.** Onde um `where` compara o `date` de um instante armazenado com um dia,
por `==`, `<`, `<=`, `>` ou `>=`, a instrução também limita o próprio instante, em UTC e com folga para qualquer fuso. O índice
da coluna então encontra os poucos dias em volta, e a condição escolhe entre eles:

<!-- example:goql
entity Sale {
  id: Uuid @primary;
  sold_at: DateTime;
  amount: Decimal;
}
-->
```goql
query sales_of_day(tz: String, day: Date) {
  from s in Sale
  let local = s.sold_at in zone tz
  where local.date == day
  select s
}
```

Isso vale no `where` de uma query, de um `update` e de um `delete`, para uma condição que precisa ser verdadeira: não para uma sob `||`
ou `!`, não para `!=`, e não em um `where` que vem depois de `take`, `pick` ou `group`, cujas linhas nenhum índice tem. O dia é um parâmetro ou um valor igual em todas as linhas, e não um membro da linha, uma query entre
parênteses nem uma função do banco. Os outros membros, como `local.year`, são calculados para cada linha. Um fuso tem um
intervalo quando é uma coluna de uma tabela que é lida ou é o mesmo em todas as linhas: um que vem de uma função do banco ou de uma query, ou é calculado a partir de uma
coluna, como `s.shop.tz ?? tz`, não tem.

Um fuso que o banco não conhece é recusado mesmo que nenhuma linha esteja perto do dia, quando o fuso é o mesmo em todas as linhas. Um
nome errado em uma coluna (`in zone s.zone`) só é recusado se a linha dele estiver entre as que os limites deixam.

Para não ler mais do que o dia, compare a coluna com [os dois instantes em que ele começa e termina](#o-instante-de-uma-data-e-de-uma-hora).

### O instante de uma data e de uma hora

`datetime(day, time, zone)` faz o caminho de volta: de uma data e uma hora de um lugar para o instante, um `DateTime`. O dia é um
`Date`, a hora um `Time` e o fuso um `String`, cada um um literal, um parâmetro, um valor da sessão, um membro ou o que é
calculado a partir deles. O começo de um dia é a sua meia-noite:

<!-- example:goql
entity Tenant {
  id: Uuid @primary;
  tz: String;
}

entity Pass {
  id: Uuid @primary;
  tenant: Tenant;
  until: DateTime;

  rules {
    index(tenant, until);
  }
}
-->
```goql
query valid_passes(tenant: Tenant, day: Date) {
  from p in Pass
  where p.tenant == tenant && p.until > datetime(day, "00:00", p.tenant.tz)
  select p
}

query passes_that_end(begins: Date, ends: Date, tz: String) {
  from p in Pass
  where p.until >= datetime(begins, "00:00", tz) && p.until < datetime(ends, "00:00", tz)
  select p
}
```

**Um fim exclusivo se compara assim, e não pelo dia.** Quando uma linha diz até quando vale, e o fim do dia 10 é guardado como a
meia-noite do dia 11, esse instante tem a data do dia 11. `(p.until in zone tz).date >= day` devolve então a linha também no
dia 11, quando ela já não vale.

- O filtro usa o índice do instante, quando os argumentos não vêm da linha desse índice: um parâmetro, um literal, um valor da
  sessão ou um membro de outra linha, como `p.tenant.tz` aqui. Sob uma policy, o membro de outra linha é a exceção: veja abaixo.
- **Onde os relógios mudam, é o mais tarde de dois instantes**, nos dois bancos. Uma hora que eles pulam é lida como se ainda não
  tivessem mudado: em Nova York, `02:30` de 2026-03-08 é `03:30` lá, 07:30 UTC. Uma hora que eles mostram duas vezes é a segunda:
  `01:30` de 2026-11-01 é 06:30 UTC, e não 05:30.
- **Uma meia-noite que acontece duas vezes também é a segunda.** Onde os relógios voltam por cima da meia-noite, como nos Açores a
  cada outubro, a primeira hora desse dia fica antes de `datetime(day, "00:00", tz)`. Onde eles pulam a meia-noite, como em São
  Paulo até 2018, o dia começa à 01:00, e `datetime` dá esse instante.
- O fuso é [o de `in zone`](#o-dia-de-um-instante): um nome da IANA, `ORM677` para uma constante que não é um, e uma exceção ou
  um comando que falha para um valor que não é um. As regras dos fusos vêm dos mesmos lugares, então os dois bancos podem dar
  instantes diferentes onde elas diferem: nos anos antes de 1972, para alguns fusos.
- Quando falta o dia, a hora ou o fuso, falta o resultado.
- `DateOnly.MinValue` dá `DateTime.MinValue` e `DateOnly.MaxValue` dá `DateTime.MaxValue`, em qualquer hora e em qualquer fuso.
- Um `LocalDateTime` é dado por suas partes, `datetime(v.at.date, v.at.time, tz)`.
- Um `check`, uma policy, um índice, uma chave e um `@default` não o aceitam, porque as regras de um fuso mudam: o valor seria o
  das regras antigas. Guarde o instante em um membro, com `s.until = datetime(day, time, tz)` em uma mutation.

**Sob uma policy, o PostgreSQL não usa índice para uma função de outra linha.** Para um papel que uma [policy](multi-tenancy.md)
alcança, ele avalia a policy antes de uma função que lê uma linha, como `datetime(day, "00:00", p.tenant.tz)`. O filtro de
`valid_passes` lê então todos os passes do tenant e calcula o instante para cada um: em 20.000 linhas, meio segundo em vez de meio
milissegundo. O resultado está certo, e o build não avisa. Dê nome aos instantes com um `let`
[antes de `from`](shapes-joins-and-subqueries.md#antes-de-from), que são dois valores para a consulta inteira, e o índice atende aos dois
limites:

<!-- example:goql
entity Tenant {
  id: Uuid @primary;
  tz: String;
}

entity Pass {
  id: Uuid @primary;
  tenant: Tenant;
  until: DateTime;

  rules {
    index(tenant, until);
  }
}
-->
```goql
query passes_that_end_on(tenant: Uuid, day: Date, next: Date) {
  let tz = max(from t in Tenant where t.id == tenant select t.tz)
  let begins = datetime(day, "00:00", tz)
  let finish = datetime(next, "00:00", tz)
  from p in Pass
  where p.tenant.id == tenant && p.until >= begins && p.until < finish
  select p
}
```

Quando cada linha tem um fuso próprio, compare o dia, `(p.until in zone p.tenant.tz).date == day`: o build acrescenta
[limites](#o-dia-de-um-instante) que o índice atende também sob uma policy.

**Antes da 0.1.0-alpha.7**, só no PostgreSQL, duas funções do banco dão o mesmo instante:

```goql
module dates

function local_at(day: Date, time: Time): LocalDateTime = postgres::"pg_catalog.datetime_pl"
function instant_of(zone: String, local: LocalDateTime): DateTime = postgres::"pg_catalog.timezone"
```

Outro módulo chama `dates.instant_of(t.tz, dates.local_at(day, time))`. Nada julga o fuso ali: o PostgreSQL lê `-03:00` como três
horas a *leste*, e dá um instante errado sem erro. Escreva `datetime` no lugar.

## Aritmética

`+ - * / %` e `-` unário funcionam com números, no `where`, nos membros de `select { … }`, no `order by` e no lado direito de uma
atribuição. Uma constraint `check` também calcula, com [seus próprios limites](types-and-constraints.md#check-constraints). O tipo do resultado é o que o C# daria:

| Operandos | Resultado |
| --- | --- |
| `Byte`, `Short`, `Int` entre si | `Int` |
| `Long` com `Byte` … `Long` | `Long` |
| `Float` com `Byte` … `Float` | `Float` |
| `Double` com `Byte` … `Double` | `Double` |
| `Decimal` com `Byte` … `Long` ou `Decimal` | `Decimal` |
| `Decimal` com `Float` ou `Double` | erro de build, em aritmética e em comparações |
| `Date` com um número de dias, ou dois `Date` | [um `Date`, ou os dias entre eles](#dias-de-uma-data) |
| `Char`, `Bool`, `Uuid`, `DateTime`, `LocalDateTime`, `Time`, JSON | erro de build |

- `-` unário dá `Int` para `Byte`, `Short` e `Int`, e o tipo do operando nos demais casos.
- Um literal numérico assume o tipo do outro lado quando o valor cabe; senão, um número inteiro é um `Int`, `Long` ou `Decimal`, e um
  número com fração, um `Double`.
- A divisão de inteiros trunca em direção a zero, e `%` assume o sinal do dividendo. Um divisor zero de um inteiro, escrito ou calculado a partir de literais (`1 - 1`), ou um literal de um `Decimal`, é um
  erro de build. `%` de um `Float` ou `Double` é um erro de build.

### Dias de uma data

Um `Date` aceita dias: `day + n` e `day - n` são um `Date`, e `last - first` é o `Int` dos dias entre eles, negativo quando `last`
vem antes.

<!-- example:goql
entity Booking {
  id: Uuid @primary;
  starts: DateTime @index;
  first_day: Date;
  last_day: Date?;
}
-->
```goql
query bookings_of_day(day: Date, tz: String) {
  from b in Booking
  where b.starts >= datetime(day, "00:00", tz) && b.starts < datetime(day + 1, "00:00", tz)
  order by b.starts
  select { b.id; nights = b.last_day - b.first_day }
}

mutation stay_longer(booking: Uuid, days: Int) {
  update Booking b where b.id == booking set { b.last_day += days }
}
```

A janela de um dia acima, da meia-noite dele até a próxima, recebe um parâmetro só e usa o índice de `starts`. Também usam um
índice `where b.first_day >= day + 1` e `where local.date == day + 1`, cada um o seu.

- O `Date` fica à esquerda, e o número é um `Int` ou um `Short`. `1 + day`, um `Long`, um `Decimal`, `day + day` e `day * 2` são
  `ORM065`, que diz o que escrever.
- **Um `DateTime`, um `LocalDateTime` e um `Time` não aceitam número e não têm diferença** (`ORM065`): poderia ser de dias, de horas
  ou de segundos. Escreva `(b.starts in zone tz).date + 1` ou `b.local.date + 1`, ou
  [uma duração](#horas-minutos-e-segundos-de-um-instante), como em `b.starts + hours(1)`.
- Quando falta um dos lados, falta o resultado.
- **Um dia fora do calendário do C# nunca vira null, e ali os dois bancos diferem.** O PostgreSQL continua no ano 10000: um `where`
  compara com ele como deve, uma escrita o grava, e o C# falha ao lê-lo. No SQLite a instrução falha, também em um `where`, para qualquer
  resultado fora de 0001-01-02 a 9999-12-30. No PostgreSQL, o dia seguinte a 9999-12-30 é lido como `DateOnly.MaxValue`, mas não é igual a
  ele em uma query.
- `DateOnly.MaxValue` e `DateOnly.MinValue` continuam os mesmos com qualquer número de dias, então um período sem fim continua sem
  fim. Os dias entre um deles e outro dia fazem a instrução falhar: dê antes outro valor a essa linha, como em
  `b.last_day == "9999-12-31" ? null : b.last_day - b.first_day`.
- Um `check`, um membro calculado e um índice sobre ele aceitam o mesmo, com os mesmos erros: uma linha cujo resultado falha é
  recusada, o que fora do calendário só o SQLite faz. O SQLite calcula com funções que o provider registra em cada conexão
  (`goodb_add_days`, `goodb_days_between`), então outra ferramenta que escreve em uma tabela assim, ou que lê uma `view` com esse
  cálculo, precisa delas.
- Não há meses nem anos para somar.

### Horas, minutos e segundos de um instante

Um `DateTime` e um `LocalDateTime` aceitam uma duração, `seconds(n)`, `minutes(n)` ou `hours(n)`, com `+` e `-`. O resultado é um
instante do mesmo tipo.

<!-- example:goql
entity Lease {
  id: Uuid @primary;
  until: DateTime @index;
  grace: Int?;
}
-->
```goql
mutation extend(lease: Uuid, by: Int) {
  update Lease l where l.id == lease set { l.until += minutes(by) }
}

query expired() {
  from l in Lease
  where l.until < now() - seconds(30)
  order by l.until
  select { l.id; closes = l.until + hours(1); frees = l.until + minutes(l.grace) }
}
```

- **Deixe o membro sozinho, por causa do índice.** O índice de `until` serve a `l.until < now() - seconds(30)`. Ele não serve a
  `l.until + seconds(30) < now()`, que calcula um valor para cada linha. Quando o número está na linha, como em
  `l.starts + minutes(l.length)`, faça dele um [membro calculado](advanced-units.md#membros-calculados-de-uma-linha) com um índice e leia o membro
  (`l.ends`): o PostgreSQL não usa esse índice para a conta escrita na query.
- O instante fica à esquerda, e `n` é um `Int` ou um `Short`, que pode ser negativo. Um `Long`, um `Decimal` e `minutes(5) + l.until` são
  `ORM065`, que diz o que escrever.
- **Uma duração não é um valor.** Nenhum membro, parâmetro, `let` ou `select` guarda uma: passe o número. Duas se somam uma depois da
  outra, como em `l.until + hours(1) + minutes(30)`.
- **Não existe `days(n)`**: um dia de um lugar tem 23 ou 25 horas quando os relógios mudam. Escreva
  `datetime(day + 1, "00:00", tz)` para o próximo dia de um lugar, e `hours(24)` para 24 horas.
- Um `Date` aceita [dias](#dias-de-uma-data), e um `Time` não aceita nada: ele não tem um dia para o qual passar.
- Uma hora de um `LocalDateTime` é a do relógio na parede, que não conhece mudança de horário.
- Quando falta o instante ou o número, falta o resultado, e o tipo dele em C# é opcional.
- **Um instante fora do calendário do C# nunca vira null, e ali os dois bancos diferem**, como em um `Date`. O PostgreSQL continua no
  ano 10000: um `where` compara com ele, uma escrita o grava, e o C# falha ao lê-lo. No SQLite a instrução falha, também em um `where`, e
  também quando o resultado é o próprio primeiro ou último instante. `DateTime.MaxValue` e `DateTime.MinValue` continuam os mesmos com
  qualquer duração, então um lease sem fim continua sem fim.
- Um `check`, um membro calculado, também com `@stored`, e um índice sobre ele aceitam o mesmo: `check(until >= starts + minutes(5))`. O SQLite calcula com
  `goodb_add_seconds`, que o provider registra em cada conexão, então outra ferramenta que escreve em uma tabela assim, ou que lê uma
  `view` com esse cálculo, precisa dela.
- Uma função do seu módulo chamada `minutes` [vem primeiro](#as-funções-da-linguagem), e `std.minutes(n)` é a da linguagem.

### Cálculos com literais

Um cálculo só com números inteiros precisa caber no tipo em que é calculado, como o C# exige (CS0220): senão, é um
erro de build, `ORM065` em uma unit e `ORM132` em um `check`. Isso vale para cada passo e para um sinal, então tanto
`2000000000 * 2` quanto `-(-2147483647 - 1)` são recusados onde são calculados como `Int`. O tipo é o do
cálculo: com um membro `Long` `big`, `big < 2000000000 * 2` é calculado como `Long`, e ao lado de um membro `Double`,
`d < 2000000000 * 2` é calculado como `Double`, então os dois são aceitos. Em um `check`, um passo de números inteiros que cabe
no seu tipo permanece nele: em `d < 1000000000 * 2 * 2`, o primeiro produto é um `Int`, o segundo é calculado a partir dele, e o
check é recusado. Escreva `2.0` para calcular em `Double`.

Nenhum sufixo escreve um `Long`. Um número inteiro além de `Int` é um, então escreva o resultado (`4000000000`) onde um `Long` é aceito,
como em um membro de `select { … }` ou ao lado de um membro `Long`. Um `Int` não consegue guardá-lo de forma alguma. Nenhum tipo inteiro é maior
que `Long`.

### Decimal

Os dois bancos dão os mesmos dígitos. `+ - * %` são exatos, e `/` é arredondado para 12 casas decimais, com o meio afastado de zero. Um valor calculado
que é armazenado ou retornado é arredondado, só quando é mais longo, para os 28 dígitos significativos que um `decimal` guarda. O SQLite calcula com
funções que o provider registra em toda conexão (`goodb_decimal_*`), então o SQL executado por outra ferramenta no mesmo arquivo não as tem.

Um número inteiro comparado com um `Decimal` é comparado exatamente, como no C#: `a.n == x` com `x = 1.0000000000000000001` é falso para `n = 1`.
Um número inteiro comparado com um `Float` ou um `Double` é antes convertido para ele, como no C#: `a.n == x` com um `Float` `x = 16777216` é
verdadeiro para `n = 16777217`. O SQLite não tem precisão simples, então o provider registra a função `goodb_single` para isso; um `check` que
compara uma coluna `Int` ou `Long` com um `Float` a usa, e outra ferramenta que grave em uma tabela assim também precisa dela.

Um `check`, `min`, `max`, `range` ou `one_of` do schema que faz uma comparação dessas agora grava a conversão na sua definição, então o
próximo `EnsureCreated` ou migration que o criar a grava. Uma constraint que já existe permanece como está até você substituí-la,
com um bloco `sql` de uma migration.

No SQLite, uma igualdade ou `in` com uma coluna inteira continua usando o índice da coluna; `<`, `<=`, `>`, `>=` entre uma coluna inteira e um
`Decimal` não usam.

### Onde os bancos diferem

| Caso | PostgreSQL | SQLite |
| --- | --- | --- |
| Inteiro além do intervalo do seu tipo | A instrução falha, também para um `Byte`, que é um `smallint`. | Armazenado ou calculado em 64 bits; lê-lo como o tipo do membro falha. |
| Inteiro ou real dividido por zero | A instrução falha. | NULL: um `where` descarta a linha, uma coluna obrigatória o recusa, uma opcional o armazena, e um valor selecionado obrigatório falha na leitura. |
| `Decimal` dividido por zero | A instrução falha. | A instrução falha. |
| `Float` | Precisão simples. | Precisão dupla: os últimos dígitos podem diferir. |
| Gravar um NaN `Float` ou `Double` | Armazenado. | A chamada lança uma exceção. |
| Gravar texto com um caractere NUL | A chamada lança uma exceção. | Armazenado. |
| Gravar texto com um substituto sem par | A chamada lança uma exceção. | Armazenado com U+FFFD no lugar, sem erro. |
| `-0.0` em um `Float` ou `Double` | Lido como foi gravado. | Lido como `0.0`. |
| Escala de um `Decimal` | Mantida: `1.50` é lido como `1.50`. | Não mantida: `1.50` é lido como `1.5`, e `100` como `100.0`. Os valores são iguais. |

## Casts

`value as Type` diz outro tipo para um valor. O que se converte sozinho, como um `Int` com um `Long` ou um `Decimal`, não precisa de nenhum.

```goql
entity Part {
  id: Uuid @primary
  number: Int
  code: String
  done: Int
  total: Int
}

query part_rates() {
  from p in Part
  where p.total != 0
  select {
    rate = p.done as Decimal / p.total      # 1 / 3 is 0 with Int, and 0.333… with Decimal
    label = "A-" + (p.number as String)     # a number does not join a text by itself
    number = p.code as Int                  # Int?: null when the text is no whole number
  }
}
```

Ele se liga mais forte que qualquer operador, e não precisa de parênteses como argumento de uma função: `length(p.number as String)`.

| De | Para | Resultado |
| --- | --- | --- |
| um número | um número mais amplo que comporta todos os valores dele | o mesmo valor |
| `Short`, `Int`, `Long` | `String` | os dígitos |
| `Uuid` | `String` | minúsculas, com hifens |
| `String` | um número, `Uuid`, `Bool`, `Date` | sempre opcional: null quando o texto não é um |
| um `scalar` | sua base, e de volta | o mesmo valor; as regras do scalar não são verificadas |

**Nenhum cast falha quando a instrução roda**, e null continua null. Um texto só é um valor quando está escrito como o Goodb o escreve, nos dois
bancos: `42`, `-1.50`, `true`, `2026-12-30`, um `Uuid` em minúsculas com hifens. Espaços, `+`, separadores de milhar, zeros à esquerda (`007`),
expoentes (`1e3`), `-0`, um número além do intervalo do tipo e um dia que não existe são null. Um texto para um `Float` ou um `Double`
tem no máximo 1.100 caracteres.

Um texto convertido para `Decimal` e armazenado é um valor que o banco calcula, então o PostgreSQL o arredonda para a escala da coluna.

Todo o resto é `ORM668`, que diz o que escrever no lugar:

- **O que pode perder algo**: um `Long` ou um `Decimal` para `Int`, e também `Int` para `Float`, e `Long` para `Float` ou `Double`, que
  não comportam todos os valores.
- **`Decimal`, `Float` e `Double` para `String`**: os dois bancos não escrevem os mesmos dígitos. Selecione o número, e escreva-o em C#.
- **`DateTime` para `Date`**: o dia depende do fuso horário. Escreva `(s.sold_at in zone tz).date`
  ([o dia de um instante](#o-dia-de-um-instante)), e `datetime(day, "00:00", tz)` para o caminho de volta.
- **Um scalar para um tipo que não é a sua base**: passe pela base, como em `(p.quantity as Int) as String`.

Um cast para o tipo que o valor já tem é `ORM669`. `as` não é aceito em um `check`, uma policy, um índice, um `@default` ou uma
migration (`ORM674`), e o item de um `Map` é convertido entre parênteses: `(p.labels["size"]) as Int`. O item é da base de um scalar, como é o tipo C#
do map.

**O `count` conta linhas, não importa o que elas selecionam.** `count(from x in g select x.used_at)` conta também aquelas em que `used_at`
é null: ele não é o `count(coluna)` do SQL. Para contar só as linhas que têm um valor, diga isso com `where x.used_at is not null`:

| GoodbQL | SQL no PostgreSQL |
| --- | --- |
| `count(from x in g select x.used_at)` | `CAST(count(*) AS integer)` |
| `count(from x in g where x.used_at is not null)` | `CAST(count(*) FILTER (WHERE "c"."used_at" IS NOT NULL) AS integer)` |

O SQLite recebe o mesmo, sem o `CAST`.

**Alguns agregados são calculados no tipo que se pede.** `count(…)` é um `Int`, e falha além de 2.147.483.647 linhas;
`count(…) as Long` não. O mesmo vale para `sum` de um `Int`, um `Short` ou um `Byte` `as Long`, `sum` de um `Long` `as Decimal`, e `sum` e
`average` de um `Float` `as Double`. Outro tipo ainda passa primeiro pelo do próprio agregado: um `sum` de um `Int` `as Decimal`
ainda pode estourar um `Int`. Escreva o cast na chamada: `let n = count(g) as Long`, e não `n as Long` depois de um `take`.

**Uma coluna sob um cast não usa o seu índice.** `where p.number as String == text` lê todas as linhas; para achar uma linha por um número, compare
a coluna com um parâmetro do tipo dela.

## Texto

| Forma | Significado |
| --- | --- |
| `a + b` | Concatenação de `String` e `Char`, com pelo menos um `String`. |
| `contains(s, x)`, `starts_with(s, x)`, `ends_with(s, x)` | `x` tomado literalmente, sensível a maiúsculas. Um `x` vazio casa com todo texto que não esteja ausente. |
| `s like "a%_"` | Um padrão **literal**, sensível a maiúsculas: `%` é qualquer sequência, `_` um caractere, `\\%`, `\\_`, `\\\\` são eles mesmos. Um parâmetro é um erro de build. |
| `lower(s)`, `upper(s)` | O SQLite muda só letras ASCII (warning `ORM066`); o PostgreSQL segue a collation do banco. |
| `trim(s)` | Remove o que o `char.IsWhiteSpace` do C# aceita. |
| `length(s)` | Um `Int` que conta code points, e não as unidades UTF-16 do C#. De um `Bytes`, os bytes dele. |

Onde o primeiro argumento está ausente, o resultado também está. Estas são [funções da linguagem](#as-funções-da-linguagem).

A concatenação segue o SQL: se **qualquer um dos lados estiver ausente, o resultado está ausente**. O C# o trataria como texto vazio. Escreva
`(u.nickname ?? "") + u.name` para ter isso.

## As funções da linguagem

`upper`, `lower`, `trim`, `length`, `starts_with`, `ends_with`, `contains`, `has_key`, `now`, `datetime`,
`seconds`, `minutes` e `hours` são chamadas pelo nome, sem declaração, e um valor não tem métodos.

| Função | Recebe | Dá |
| --- | --- | --- |
| `upper(text)`, `lower(text)`, `trim(text)` | um `String` | `String` |
| `starts_with(text, sought)`, `ends_with(text, sought)`, `contains(text, sought)` | dois `String` | `Bool` |
| `length(value)` | um `String` ou um `Bytes` | `Int` |
| `has_key(map, key)` | um `Map` e uma chave dele | `Bool` |
| `now()` | nada | `DateTime` |
| `datetime(day, time, zone)` | um `Date`, um `Time` e um `String` | `DateTime`, [o instante de um lugar](#o-instante-de-uma-data-e-de-uma-hora) |
| `seconds(n)`, `minutes(n)`, `hours(n)` | um `Int` ou um `Short` | [uma duração](#horas-minutos-e-segundos-de-um-instante), só ao lado de um instante |

- **A sua função vem primeiro.** Em um módulo que declara `function lower(value: String): String = "lower"`, `lower(x)` é
  essa, e `std.lower(x)` é a da linguagem. `std.` pode ser escrito em qualquer lugar.
- **Os nomes ficam livres** para tudo o que não é função: um parâmetro `now: DateTime` é `now`, e `now()` é o relógio.
- `std`, `session` e `pg` não dão nome a módulo, linha, `let`, binding de `with`, lambda ou parâmetro (`ORM064`): um `.`
  depois deles começa um nome da linguagem.
- `upper`, `lower`, `trim` e `length` podem ser chave de um [índice](types-and-constraints.md#um-índice-sobre-uma-função). Um
  `check` e uma policy não chamam nenhuma delas. Um `check` aceita uma duração ao lado de um instante.
- `contains` é de um texto. Em uma coleção de valores se procura com `x in p.tags`.

## Escolhas

`c ? a : b` recebe uma condição `Bool` e dois valores de um mesmo tipo, ou números dos quais um se converte implicitamente no outro. Uma condição
ausente toma `b`. `a ?? b` dá `a`, ou `b` quando `a` está ausente; `a` precisa poder estar ausente, a menos que seja um `String`. Ele também é
escrito em um [check e uma policy](types-and-constraints.md#check-constraints), e `a.x ??= b` o atribui
([atribuindo só o que está faltando](mutations.md#atribuindo-só-o-que-está-faltando)).

Um dos dois valores de um `? :` pode ser `null`. O outro dá o tipo, e o resultado pode estar ausente, como um membro opcional pode:

<!-- example:goql
entity Ticket {
  id: Int @primary
  state: String
  deadline: DateTime
}
-->
```goql
function while_open(state: String, deadline: DateTime) { state == "Open" ? deadline : null }

query deadlines() {
  from t in Ticket
  order by t.state == "Open" ? t.deadline : null, t.id
  select { t.id; due = while_open(t.state, t.deadline) }      # due: DateTime?
}
```

Ele vai onde quer que um valor seja calculado, e pode ser aninhado: `a ? (b ? x : null) : null`. Uma comparação com um resultado
ausente também é ausente, então um `where` deixa a linha de fora, e `??` dá um valor a ele. Dois valores `null` são recusados
(`ORM065`), pois nada dá o tipo.

## Ordenação

`order by` aceita qualquer expressão ordenável que leia pelo menos um membro, cada chave `ascending` (o padrão) ou `descending`:

<!-- example:uses user, post -->
```goql
query posts_by_weight(bonus: Int) {
  from p in Post
  order by p.author.name, length(p.title) * 2 + bonus descending, p.summary ?? p.title
  select p
}
```

Um membro pode ser alcançado por referências. Uma chave que pode estar ausente
(um membro opcional, um atrás de uma referência opcional, um parâmetro `Type?` ou uma expressão com um operando desses) segue a mesma regra. Um valor ausente é ordenado como no `OrderBy` do C# em todos os
bancos: primeiro na ordem ascendente, por último na descendente.

O PostgreSQL faz o contrário por conta própria, então, para uma chave dessas, o SQL diz `NULLS FIRST` ou `NULLS LAST`. Um índice com a ordem
padrão não serve a uma cláusula dessas, e o PostgreSQL ordena as linhas. Membros obrigatórios, e o SQLite, não são afetados.

A cláusula fica de fora onde o `where` mostra que o membro está lá, o que não muda nenhuma linha nem a ordem:

<!-- example:goql
entity Item {
  id: Uuid @primary
  shop_id: Uuid
  published_at: DateTime?

  rules { index(shop_id, published_at desc, id desc) }
}
-->
```goql
query newest(shop: Uuid, since: DateTime) {
  from p in Item
  where p.shop_id == shop && p.published_at >= since      # an item without a date does not pass
  order by p.published_at descending, p.id descending     # so PostgreSQL reads four rows of the index
  take 4
  select { p.id }
}
```

O que mostra isso é uma comparação desse mesmo membro, também `as` outro tipo de número, com `==`, `!=`, `<`, `<=`, `>` ou `>=`, um `in`, ou
`is not null`, sozinha ou unida por `&&`. Todo o resto mantém a cláusula:

- Uma linha sem o valor pode passar por um lado de um `||` ou de um `or where`, por uma condição sob `!`, por uma com `when` e por um `not in` de um
  parâmetro de lista, que pode estar vazia. Também pode passar pelo `on` de um `left join`, que dá a linha da esquerda sem uma da direita.
- Nenhuma linha dessas passa pelo `on` de um `join`, por um `like`, por um `not in` de valores escritos ou pela comparação de um número inteiro com um
  tipo para o qual ele é convertido, como um `Decimal`, mas o Goodb não os avalia.
- Um `where` antes de um `take` ou de um `pick` não é lido para um `order by` depois dele, e uma chave que é uma expressão sempre tem a cláusula.

Qual índice serve a qual consulta no PostgreSQL:

| A consulta | O índice |
| --- | --- |
| O `where` dela mostra, de uma das formas acima, que o membro está lá | O comum, como `index(shop_id, published_at desc, id desc)` o declara |
| Qualquer outra, `ascending` ou `descending`, também onde nenhuma linha sem o valor passa | Um da sua própria migration, com `(published_at ASC NULLS FIRST)` ou `(published_at DESC NULLS LAST)`, e cada um também serve à outra direção |

Nenhum dos dois índices serve à outra consulta. Onde as linhas sem valor não interessam, ou ficam de fora de uma forma que não é avaliada,
escreva `is not null` no `where`.

### Texto

A ordem dos textos é a do banco: o Goodb não escreve `COLLATE`, nem para `order by` nem para `<`, `<=`, `>` e `>=` entre textos.
O PostgreSQL segue a collation do banco; o SQLite compara bytes, então as letras maiúsculas vêm antes das minúsculas e as acentuadas
vêm por último. Com as palavras `ana`, `Bruno` e `Álvaro`:

<!-- example:goql
entity Word {
  id: Int @primary;
  text: String;
}
-->
```goql
query words_in_order() { from w in Word order by w.text select { w.text } }

mutation remove_words_below(bound: String) { delete Word w where w.text < bound }
```

| | PostgreSQL (`en_US.utf8`) | SQLite |
| --- | --- | --- |
| `words_in_order()` | `Álvaro`, `ana`, `Bruno` | `Bruno`, `ana`, `Álvaro` |
| `remove_words_below("C")` remove | as três | `Bruno` |

Assim, a collation também decide quais linhas um filtro de intervalo de um `update` ou de um `delete` alcança. `==` e `!=` não são afetados por ela
(com uma collation determinística, que os bancos PostgreSQL têm a menos que uma sua diga o contrário). A collation de um banco
PostgreSQL depende de onde ele foi criado: as imagens `-alpine`, por exemplo, ordenam `en_US.utf8` como bytes.

## Filtros opcionais

Uma cláusula que depende de um parâmetro que pode estar ausente diz isso com `when`:

<!-- example:uses user, post -->
```goql
query search_posts(status: String, author: String? = null, title: String? = null) {
  from p in Post
  where p.status == status
  where p.author.email == author when author
  where p.title == title || p.status == title when title
  select p
}
```

A cláusula só faz parte do comando quando o valor não é null, e então por inteiro. `when` recebe um parâmetro `Type?`, com ou sem
default, ou vários unidos por `&&`; um que não pode estar ausente é `ORM069`. Ele pergunta se há um valor: `when flag`
em um `Bool?` também se aplica para `false`.

Um parâmetro `Type? = null` usado em uma cláusula cujo `when` não o nomeia é um erro que mostra a cláusula a escrever (`ORM061`),
a menos que esteja à esquerda de `??`, em `is null`, ou seja lido [onde uma condição pergunta antes](#onde-uma-condição-pergunta-antes). Um sem esse default é `ORM065` onde é comparado ou pesquisado. O SQL é
montado a partir de pedaços fixos em tempo de build.

### Entre parênteses

`when` funciona do mesmo jeito em toda query entre parênteses de uma query: em `any`, `all`, `count` e nas demais agregações, em um `let` e em
uma coleção selecionada. Ele cobre o `where`, o `skip` ou o `take` que encerra, e nada ao redor:

<!-- example:goql
entity Customer {
  id: Uuid @primary;
  name: String;
  orders: Set<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  day: Date;
}
-->
```goql
query with_orders(since: Date? = null) {
  from c in Customer
  where any(from o in c.orders where o.day >= since when since)
  order by c.name
  select c
}
```

Sem `since`, isso é todo cliente que tem um pedido: o filtro é deixado de fora, e o `any` permanece. Para deixar de fora a condição inteira, encerre
a cláusula externa com o `when`: `where any(from o in c.orders where o.day >= since) when since`. Uma cláusula dentro de uma que é deixada
de fora vai junto com ela. O que a query interna seleciona, junta ou usa para ordenar não é cláusula com `when` próprio, então a cláusula ao redor responde pelos
parâmetros ali.

Uma mutation não deixa filtro nenhum de fora, nem mesmo nos parênteses dela.

### Onde uma condição pergunta antes

O que uma condição mostrou que está lá é lido como presente: um parâmetro `Type?` é então comparado e pesquisado como qualquer outro.
Serve para os lugares que não têm `when`, como um `select`, um `order by` e uma mutation, e para um parâmetro que decide só uma parte
de uma condição:

<!-- example:goql
entity Item {
  id: Int @primary;
  code: String;
  maker: String;
}
-->
```goql
query by_priority(first: String?, second: String?) {
  from i in Item
  order by i.id
  select { i.id; rank = first is not null && i.code == first ? 0 : second is not null && i.maker == second ? 1 : 2 }
}

mutation forget(code: String, maker: String?) {
  delete Item i where i.code == code || (maker is not null && i.maker == maker)
}
```

| Mostra que `p` está lá | Onde |
| --- | --- |
| `p is not null && …`, `p is null \|\| …` | à direita, também através de parênteses e de uma cadeia maior |
| `p is not null ? … : …` | no primeiro valor |
| `p is null ? … : …` | no segundo valor |
| `!(p is null)` | como `p is not null` |

Vale em uma query entre parênteses escrita ali, e termina com aquela parte: em `(p is not null && i.code == p) || i.maker == p`
o último `p` pode estar ausente, e é recusado (`ORM065`). Um `let` antes da condição é lido como foi escrito, sem ela. Vale só para
parâmetros: um membro que pode estar ausente é comparado como antes. `skip` e `take` continuam precisando de `when`.

Cada forma diz outra coisa sobre as linhas quando não há valor:

| | Sem um valor |
| --- | --- |
| `where i.code == p when p` | todas as linhas; o filtro não está no SQL |
| `where p is null \|\| i.code == p` | todas as linhas; o filtro fica no SQL |
| `where p is not null && i.code == p` | nenhuma linha |

Para deixar um filtro de uma query de fora, escreva `when`: o banco de dados então planeja o comando sem o filtro. Escreva
`p is null || …` onde não há `when`, como em uma mutation, e `p is not null && …` onde nada pode corresponder sem um valor.

**Em um `update` ou um `delete`, `where p is null || …` sozinho grava ou remove todas as linhas quando `p` fica sem valor.** Escreva
`p is not null && …` ali, a menos que seja isso o que você quer.

### Um filtro ou outro

Cada `where` é mais uma condição. `or where`, logo depois de um `where`, é outra forma de passar por aquele mesmo filtro:

<!-- example:goql
entity Product {
  id: Uuid @primary;
  tenant_id: Uuid;
  name: String;
  code: String;
}
-->
```goql
query search_products(tenant: Uuid, name: String? = null, code: String? = null) {
  from p in Product
  where p.tenant_id == tenant
  where p.name == name when name
  or where p.code == code when code
  order by p.id
  select p
}
```

| Informado | Condição |
| --- | --- |
| `name` e `code` | `tenant_id = … AND (name = … OR code = …)` |
| só `name` | `tenant_id = … AND name = …` |
| nenhum | `tenant_id = …` |

- Um `where` e os `or where`s logo depois dele formam um grupo, e uma linha precisa atender a um dos que estão ligados. O próximo `where`
  começa outro grupo. Os grupos são unidos por AND, então um `or where` nunca deixa passar o que outro `where` barra, nem a
  condição de um `join` ou de uma policy.
- Sem nada informado, o grupo não é condição, e **toda linha que o resto deixa passar é lida**. Quando uma busca sem filtro
  não deve encontrar nada, verifique isso antes da chamada.
- `when` cobre a cláusula inteira que ele encerra: em `where a || b when x`, as duas.
- Outra cláusula entre os dois, ou nenhum `where` antes, é um erro de sintaxe (`ORM001`).
- Um grupo em que nenhuma cláusula tem `when` é `ORM698`, que mostra o mesmo filtro com `||`.
- `update` e `delete` não têm `or where`, já que nenhum filtro deles é deixado de fora: escreva `||`.
- Não existe `and where`, que é o que um segundo `where` diz. `or` só é uma palavra antes de `where`, e pode dar nome a um parâmetro ou a um
  membro.

## Paginação

<!-- example:uses user -->
```goql
query user_page(offset: Int, size: Int) {
  from u in User
  order by u.email
  skip offset
  take size
  select u
}
```

`skip` e `take` aceitam um literal inteiro ou um parâmetro, e podem receber um `when` como o `where`. Um literal negativo é um erro de build
(`ORM068`), também como default do parâmetro; um argumento negativo lança `ArgumentOutOfRangeException`. Sem `order by`, a página não é determinística (`ORM067`,
um warning).

Em um resultado com coleções ou queries entre parênteses, a página conta as linhas raiz e é escolhida antes de os filhos serem lidos, então
só os filhos das linhas da página são lidos.

Para buscar uma página de linhas junto com a contagem total, em uma única instrução e em um único snapshot do banco, omita o `from` e selecione
os dois em um objeto:

<!-- example:uses order -->
```goql
query order_page(customer: Uuid, offset: Int, size: Int) {
  select {
    items = (
      from o in Order
      where o.customer.id == customer
      order by o.day descending
      skip offset
      take size
      select o { id; total }
    )
    total = count(from o in Order where o.customer.id == customer)
  }
}
```

O método retorna `ValueTask<OrderPageResult>` (veja [Vários resultados sem `from`](shapes-joins-and-subqueries.md#vários-resultados-sem-from)).

### A página depois de uma linha (`after`)

`skip` lê as linhas que pula, e uma linha incluída ou apagada nesse meio-tempo desloca as páginas. Escreva `after` ao lado de cada chave do
`order by` para começar depois da última linha da página anterior, cujos valores quem chama passa de volta:

<!-- example:goql
entity Member {
  id: Uuid @primary
  name: String
  created_at: DateTime

  rules { index(created_at desc, id desc) }
}
-->
```goql
query members_page(at: DateTime?, last: Uuid?) {
  from m in Member
  order by m.created_at descending after at,
           m.id descending after last
           when at && last
  take 20
  select m { id; name; created_at }
}
```

`after` fica depois da direção da sua chave e significa mais adiante nessa ordem, qualquer que seja a direção. Os valores são uma única posição:

```sql
… WHERE ("created_at", "id") < ($1, $2) ORDER BY "created_at" DESC, "id" DESC LIMIT 20
```

Chaves com direções diferentes também funcionam, como em `order by m.created_at descending after at, m.id after last`, que é
`"created_at" <= $1 AND ("created_at" < $1 OR "id" > $2)`. Um índice que começa com as chaves nessas direções encontra onde a página
começa, e não lê nenhuma linha antes dela, exceto as que empatam com a posição na primeira chave, quando as direções diferem, e também no
SQLite quando a primeira chave é um `Decimal` ou é calculada, ou a segunda é a chave primária `Int` ou `Long`. A linha dessa posição não precisa existir mais.

- **A primeira página** não tem posição: o único `when`, depois da última chave, a omite por inteiro e mantém a ordem. Um parâmetro `Type?` precisa dele.
- **Toda chave tem o seu `after`, ou nenhuma tem**, e as chaves distinguem quaisquer duas linhas: termine com a chave primária, ou com um `unique`
  cujos membros estejam presentes. Um membro que o `where` compara com um único valor também conta. Onde um `join` repete uma linha, a outra
  linha também precisa da sua chave.
- **Uma chave que pode faltar** é recusada, a menos que um `where` mostre que ela está presente, como faz `where m.seen_at is not null`, também
  um que venha antes de um `take` ou de um `pick` seguido pelo `order by`. Uma chave calculada está presente quando o `where` testa ou compara
  essa mesma expressão, como `where length(m.nick) is not null` para `order by length(m.nick)`. Quando `is not null` não aceita a expressão,
  como `m.rate * 2.0`, ou ela lê outras linhas, como `max(…)`, dê um nome a ela: `let key = …`, `where key is not null`, `order by key after …`.
- **O valor** é um parâmetro do tipo da chave, ou um `let` antes do `from`. Uma referência não é chave aqui: escreva as suas partes, como
  `m.team.id after team`.
- **Ao lado de outras cláusulas**: `skip` é recusado, e `after` também, depois de um `group`: pagine as linhas antes, numa query que é a fonte, como
  `from m in (from m in Member order by … after … take 20 select { m.team_size }) group …`. Um `pick` vem antes do `order by` com `after`. Locks de linha e
  `select distinct` são aceitos. As linhas de uma query entre parênteses podem ter a sua própria posição.

O que falta a uma posição é `ORM712`. `update` e `delete` não têm páginas (`ORM650`).

Quem guarda só a chave pode deixar a query ler o resto. O valor de um `let` não pode faltar, então `??` diz onde a página começa quando
essa linha não existe. Ele é calculado uma vez, e numa query entre parênteses uma vez para cada linha em volta dela, exceto onde não há lugar
para isso: depois de um `group`, no `on` de um `join`, numa cláusula com `when` ou num ramo que pode ser pulado, o comando pode tê-lo duas
vezes.

<!-- example:goql
entity Member {
  id: Uuid @primary
  name: String
  created_at: DateTime
}
-->
```goql
query members_after(last: Uuid) {
  let at = max(from m in Member where m.id == last select m.created_at) ?? now()

  from m in Member
  order by m.created_at descending after at, m.id descending after last
  take 20
  select m { id; name; created_at }
}
```

## As primeiras linhas de cada chave

`take` corta o resultado; `pick` escolhe linhas de cada chave. `pick n per key` mantém, das linhas de cada chave, as primeiras `n` na
ordem do `order by` anterior. Aqui, o último pedido de cada cliente:

<!-- example:uses order -->
```goql
query last_orders() {
  from o in Order
  order by o.day descending, o.id
  pick 1 per o.customer
  select o
}
```

- `n` é um literal inteiro ou um parâmetro, como em `take`. Pode haver várias chaves: `pick 2 per o.customer, o.day`.
- Um `order by` antes dele é obrigatório (`ORM667`). Linhas que empatam nele não têm ordem entre si, então termine-o com uma chave, como o `o.id`
  acima; senão, qual delas é mantida pode mudar de uma execução para outra.
- Uma chave é o que uma chave de [`group`](shapes-joins-and-subqueries.md#agrupamento) é: uma referência vale pela sua chave, as linhas em que ela está
  ausente são as de uma única chave, e um tipo que não pode ser comparado é recusado (`ORM679`). Ela pode ser calculada, e não precisa de nome.
- As linhas vêm na ordem daquele `order by`. O que é escrito depois de `pick` vale para as linhas escolhidas: outro `order by`, um
  `skip` ou `take`, e um `where`. Como depois de uma página, um `select distinct` de algo diferente do que as ordena precisa de um
  `order by` próprio, sobre o que seleciona.

Portanto, o lugar de um `where` importa. Antes de `pick` ele escolhe os candidatos, e depois dele, entre os escolhidos. Isto dá os
clientes cujo *último* pedido é grande; com o `where` primeiro, daria o último pedido grande de cada cliente:

<!-- example:uses order -->
```goql
query large_last_orders(least: Decimal, size: Int) {
  from o in Order
  order by o.day descending, o.id
  pick 1 per o.customer
  where o.total >= least
  take size
  select o { id; total }
}
```

`pick` funciona em uma `stream query`, em uma query entre parênteses, onde as linhas são as do dono, no argumento de uma agregação
e depois de um `group`. Ele não aceita `when`, e é recusado com um row lock (`ORM491`) e em um `update` ou um `delete` (`ORM650`).

É uma única instrução, com `row_number()`, nos dois bancos. O banco lê todos os candidatos, então filtre antes de `pick` o que
puder; um índice nas chaves seguidas da ordem poupa uma ordenação.

## Views

Uma `view` é uma query que o banco guarda, e que outras queries leem como leem uma entidade. Os membros dela são os do seu
`select`, com os tipos deles:

<!-- example:uses order -->
```goql
view LargeOrder {
  from o in Order
  where o.total >= 1000
  select { o.id; o.customer; o.total }
}

query large_orders(least: Decimal) {
  from o in LargeOrder where o.total >= least select o
}
```

- É uma declaração do schema, ao lado de `entity`: `PascalCase`, e com `@table("…")` antes dela para outro nome no
  banco.
- A query dela não aceita parâmetros nem valor da sessão, nem `into`. Cada coisa que ela seleciona tem um nome, e é um valor ou
  uma referência: sem objeto aninhado, sem coleção. Um `order by` precisa de um `take` ou um `pick` depois dele. O que quebra uma regra é `ORM688`.
- Uma view pode ler outras views, inclusive de outros módulos, e nunca a si mesma.
- Um [`let` antes do `from` dela](shapes-joins-and-subqueries.md#let) é um valor para todas as linhas. Um que não chama nenhuma
  função do banco, ou só funções [`@pure`](custom-types-and-database-features.md#uma-função-pura), é escrito em cada lugar que o lê, também quando ele lê linhas: o PostgreSQL
  então funde a view na query que a lê, e dois lugares podem calculá-lo duas vezes. Um que chama outra função é calculado uma vez para cada lugar de um comando que
  lê a view, e de novo no comando seguinte. O PostgreSQL não funde uma view dessas, então um join para poucas linhas lê todas as
  linhas da view.
- Ela não tem chave nem tabela. Não se grava nela, e nenhum membro de uma entidade a referencia (`ORM689`).
- No PostgreSQL, toda view é criada `WITH (security_invoker = true)`, então as policies das tabelas sob ela valem para quem lê. Uma
  unit dessas precisa dos valores da sessão que precisaria sobre as tabelas, e a role precisa de `SELECT` na view e no que a
  view lê. Isso exige PostgreSQL 15: um servidor mais antigo é recusado antes de qualquer coisa ser criada (`ORM690`).
- Uma view que outra coisa cria é uma [`external view`](custom-types-and-database-features.md#views-externas). Também é uma
  a que só o SQL consegue escrever, como uma sobre uma função do projeto que retorna várias linhas:
  [três migrations](migrations.md#views-externas) criam a tabela, depois a função e a view, e então a declaram.
- `EnsureCreated` cria as views depois das tabelas. As [migrations](migrations.md#views) as criam, e as criam de novo quando uma tabela
  que elas leem muda.

### Views que guardam as suas linhas (`@materialized`)

Uma view executa a query dela cada vez que é lida. Com `@materialized`, o PostgreSQL guarda as linhas, de modo que uma
query que custa caro roda uma vez, e as mostra até que uma mutation diga
[`refresh`](mutations.md#fazendo-o-refresh-de-uma-view-materializada):

<!-- example:uses order -->
```goql
@materialized
view CustomerTotal {
  from o in Order
  group o by o.customer into g
  select { g.customer; total = sum(from o in g select o.total) }

  rules {
    primary(customer)
    index(total desc)
  }
}

query best_customers() {
  from c in CustomerTotal order by c.total descending take 10 select c
}

mutation refresh_customer_totals() {
  refresh CustomerTotal concurrently
}
```

- **No SQLite ela é uma view comum**, cujas linhas são sempre as atuais, e o `refresh` não envia nada. Um programa que
  precisa das linhas anteriores não as encontra lá: não leia uma para saber como as coisas eram.
- `rules` vem depois da query, e aceita `primary`, `unique` e `index` sobre os membros da view. Elas não chamam nenhuma
  função: dê um nome à chamada no `select`, e indexe aquele membro. São índices do PostgreSQL, e o SQLite não ganha
  nenhum. Um `primary` não dá um tipo de chave nem `GetAsync`: leia a view com uma query. Duas linhas com uma mesma chave
  fazem a migration ou o `refresh` falhar.
- **Ela não tem policies.** O que ela guarda é o que o dono dela leu, e quem pode ler a view lê tudo. Por isso, uma que lê
  uma entidade com policy é recusada, também através de outras views (`ORM688`), e o banco é perguntado sobre row level
  security que o schema não declara antes de a view ser criada, no fim de cada migration, e quando o `EnsureCreated`
  encontra a view lá (`ORM699`).
- Ela não aceita `now()`, que seria o horário do último `refresh`.
- Um `let` antes do `from` dela que chama uma função do banco tem o valor do último `refresh`. No SQLite ele é outro em cada
  comando.
- Ela é criada com as linhas, o que leva tanto tempo quanto a query dela.

## Uma linha no máximo (`select one`)

`select one` dá a linha ou `null`, no lugar de uma lista. A `user_by_email` do início desta página retorna `ValueTask<User?>`:

```csharp
User? user = await session.UserByEmail("ada@example.com");

var known = await session.UserByEmail("ada@example.com") ?? throw new UserNotFoundException("ada@example.com");
```

`one` quer dizer **no máximo uma**, e o build prova isso: nada falha em tempo de execução, e nenhuma segunda linha é deixada de fora em
silêncio. Há prova onde

- a condição diz que cada membro da chave primária, ou de um `unique`, é igual a um valor que não é da mesma linha: um parâmetro, um
  literal, um valor da sessão ou um `let` antes do `from`. Uma referência conta pela sua chave (`b.author == author`). Um
  `unique(…, where: …)` conta onde a query também tem a condição dele; ou
- há um `take 1`, escrito como número. Com `order by`, é a primeira linha: `order by o.day descending take 1`.

Uma condição sob `when` ou `||`, um `in`, um `take` de um parâmetro e um `join` que pode encontrar várias linhas para uma não provam
nada. Nem a chave de um `group`, de uma `view` ou de `from e in (…)`: ali, só `take 1` prova. O que uma policy esconde também não
prova nada, então um `unique(tenant_id, email)` precisa de `u.tenant_id == session.tenant_id` na condição. Sem prova, o build diz isso no `one`
(`ORM707`), com o que escrever: `@unique` no membro, `order by … take 1`, ou nenhum `one`.

- O resultado nunca é uma linha só sem a palavra, nem por uma chave. Assim, um `@unique` adicionado em outro lugar não muda nenhum
  método nem nenhum JSON.
- O SQL é o mesmo com a palavra e sem ela.
- `select one u.name` dá um valor. De um membro opcional é `ORM150`, porque `null` não diria se a linha estava lá: escreva
  `select one { u.nickname }`.
- Uma `stream query`, uma query sem `from` e a query de uma `view` não aceitam `one` (`ORM708`).
- `one` só é uma palavra ali. Uma linha, um parâmetro ou um `let` pode se chamar `one`, mas não onde `select one` também significaria
  ele (`ORM709`).

Uma [query entre parênteses](shapes-joins-and-subqueries.md#queries-entre-parênteses) em um `select` também a aceita, e dá um objeto ou um valor que
pode faltar, no lugar de uma lista:

<!-- example:define customer_orders_of_one goql
entity Customer {
  id: Uuid @primary;
  orders: Bag<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  total: Decimal;
  day: Date;
}
-->

<!-- example:uses customer_orders_of_one -->
```goql
query customers_with_last_order() {
  from c in Customer
  order by c.id
  select {
    c.id
    last = (from o in c.orders order by o.day descending take 1 select one { o.id; o.total })
  }
}
```

## Listas e streams explícitos (`stream query`)

Uma `query` com `from` e sem `one` retorna `ValueTask<IReadOnlyList<T>>`: ela roda assim que é chamada, lê todas as linhas antes de retornar,
sem boxing nem cópia da lista, dá uma lista vazia (nunca `null`) quando nenhuma linha casa, e libera o reader imediatamente
para que o próximo comando de uma transação possa rodar em seguida. Uma falha em qualquer linha faz a chamada falhar.

```csharp
IReadOnlyList<Order> orders = await session.CheapestOfTheBiggest();
```

Quando quiser ler as linhas em stream, uma a uma — em uma exportação grande ou com saída antecipada —, declare `stream query` (no nível do módulo ou dentro de
um `group`):

<!-- example:goql
entity Book {
  id: Int @primary;
  title: String;
}
-->
```goql
stream query all_books() {
  from b in Book order by b.id select b
}
```

Uma `stream query` retorna `IAsyncEnumerable<T>`: nada é enviado até ela ser enumerada, cada enumeração a envia de novo, e
enquanto está aberta ela segura a conexão até a última linha ou o dispose. `stream` é palavra-chave só antes de `query` (membros,
parâmetros, aliases, grupos e units ainda podem se chamar `stream`). Escrever `stream` antes de uma query sem `from` ou antes de
uma `mutation` é `ORM584`.

**Uma stream dá uma linha do `from` principal por vez, com todas as coleções dela.** Uma coleção não é lida em stream: ela vem
dentro da sua linha, inteira (no PostgreSQL como um array tipado para cada coluna, no SQLite como um texto JSON). Muitos posts com poucos
comentários cada funcionam bem em stream. Um post com um milhão de comentários não: os comentários vêm juntos, e ficam juntos na memória.

Para uma coleção que pode ser grande, faça o stream a partir da entidade dela:

<!-- example:goql
entity Post {
  id: Uuid @primary;
}

entity Comment {
  id: Int @primary;
  post: Post;
  number: Int;
  text: String;

  rules {
    index(post, number);
  }
}
-->
```goql
stream query comments_of(post: Uuid) {
  from c in Comment
  where c.post.id == post
  order by c.number
  select c { number; text }
}
```

Um `order by` que nenhum índice atende faz o banco ordenar tudo antes de dar a primeira linha. Aqui, um
`index(post, number)` em `Comment` atende o filtro e a ordem.

`session.QueryAsync(...)` (SQL puro escrito em C#) continua sendo uma stream (`IAsyncEnumerable<T>`). A partir do .NET 10, o `System.Linq` tem
`SingleOrDefaultAsync()`, `FirstOrDefaultAsync()`, `AnyAsync()` e `ToListAsync()` para streams assíncronas sem pacote extra.

Uma query sem `from` sempre produz uma linha e retorna `ValueTask<T>` diretamente:

```csharp
var page = await session.OrdersPage(customerId, offset: 0);
var count = await session.OrderCount(customerId);
```

### Existe algum?

Para perguntar apenas se existe uma linha que casa, sem ler nenhuma linha de volta, escreva uma query sem `from` usando `any(…)`:

<!-- example:uses order -->
```goql
query has_open_order(customer: Uuid) {
  select any(from o in Order where o.customer.id == customer && o.open)
}
```

```csharp
bool open = await session.HasOpenOrder(customerId);
```
