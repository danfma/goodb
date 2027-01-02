# Grupos, coleções, funções e SQL

Organização de units em grupos, leitura e atualização de coleções de valores e tabelas de coleção, chamada de funções do banco de dados, execução de SQL puro e regras de nomes de units.

## Grupos

`group` reúne units sob uma propriedade da sessão:

<!-- example:goql
entity Product {
  id: Int @primary;
  name: String;
}
-->
```goodbql
group products {
  query by_id(id: Int) {
    from p in Product
    where p.id == id
    select one p
  }

  mutation rename(id: Int, name: String) {
    update Product p
    where p.id == id
    set { p.name = name }
  }
}
```

```csharp
await session.Products.Rename(3, "Syrup");

var products = session.Products; // a struct that holds only the session: nothing is allocated

Product? product = await products.ById(3);
```

- O nome do grupo é em snake_case, porque vira uma propriedade (`ORM052`). Agrupar é opcional: units fora de um grupo ficam diretamente na sessão.
- Um grupo contém units `query` e `mutation`, não entidades nem scalars, nem outro grupo (`ORM051`).
- Um grupo pode ser dividido em vários arquivos da mesma pasta e módulo.
- Um grupo é uma visão da sessão: as units dele rodam na [transação](sessions-and-transactions.md) aberta, quer você o alcance pela sessão ou por `transaction.Session`.
- Um tipo de resultado que o gerador declara leva o nome do grupo: `ProductsByNameResult`.

Acrescente os seus próprios membros a um grupo com um bloco extension. `Session` é a sessão de onde o grupo veio:

```csharp
extension(ProductsGroup products)
{
    public async ValueTask RenameAll(IReadOnlyDictionary<int, string> names)
    {
        await using var transaction = await products.Session.JoinOrBeginTransactionAsync();

        foreach (var (id, name) in names)
        {
            await products.Rename(id, name);
        }

        await transaction.CommitAsync();
    }
}
```

O build recusa estes nomes:

| Código | Caso |
| --- | --- |
| `ORM053` | Um grupo e uma unit fora de qualquer grupo têm o mesmo nome em C# |
| `ORM054` | Um tipo de que o grupo precisa (`ProductsGroup`, `ShopGroups`) é uma entidade, ou o grupo se chama `<module>_groups` |
| `ORM055` | Um grupo, ou uma unit fora de qualquer grupo, com o nome de um membro da sessão ou de `object`, como `dialect` ou `get_type` |
| `ORM056` | Uma unit de um grupo chamada `session`, `equals`, `get_hash_code`, `get_type`, `to_string` ou como o próprio tipo do grupo |
| `ORM057` | Duas units de um grupo, ou duas units fora de qualquer grupo, com o mesmo nome em C#, em qualquer dos arquivos |

Um grupo com o nome de uma entidade (`group product` com `entity Product`) não tem problema.

Dois módulos podem declarar cada um `group products`. Em um arquivo que importa os dois namespaces, o C# recusa `session.Products` como ambíguo (`CS9339`, ou `CS9286` em um compilador mais antigo). Importe só um deles, ou nomeie o tipo de cada grupo e crie-o a partir da sessão, que é tudo o que `session.Products` faz:

```csharp
using CatalogProducts = MyApp.Schema.Catalog.ProductsGroup;
using SalesProducts = MyApp.Schema.Sales.ProductsGroup;

var catalogProducts = new CatalogProducts(session);
var salesProducts = new SalesProducts(session);
```

## Coleções de valores

[Uma coleção de valores](references-and-collections.md#coleções-de-valores) é uma coluna, e estas instruções a leem, gravam e pesquisam. `Set<V>`, `List<V>`, `Bag<V>` e `Map<K, V>` também são tipos de parâmetro, com os tipos C# do membro.

<!-- example:define product_values goql
entity Product {
  id: Long @primary;
  tags: Set<String>;
  images: List<String>;
  titles: Map<String, String>;
}
-->

<!-- example:uses product_values -->
```goql
mutation retag(id: Long, tags: Set<String>, tag: String, language: String, title: String) {
  update Product p where p.id == id set {
    p.tags += tag
    p.titles[language] = title
  }
}

query tagged(tag: String) {
  from p in Product
  where tag in p.tags && has_key(p.titles, "en")
  select p { id; tags; images = count(p.images) }
}
```

**Escrita.** Cada instrução calcula o novo valor a partir do armazenado, então duas que rodam ao mesmo tempo mantêm os itens das duas.

| Escrito | Faz |
| --- | --- |
| `p.tags = tags` | grava a coleção inteira, a partir de um parâmetro do mesmo tipo e mesmos tipos de item |
| `p.tags += x` | um `Set` acrescenta o que não está lá; um `List` ou um `Bag` anexa. `x` é um valor ou um parâmetro do tipo da coleção |
| `p.tags -= x` | remove todo item igual a `x`, ou a um dos itens de `x` |
| `p.titles[key] = value` | define um item de um `Map` |
| `p.titles -= key` | remove um item de um `Map`, estivesse ele lá ou não |

Um `insert` que omite o membro grava uma coleção vazia. Uma instrução atribui um membro uma vez.

**Pesquisa.** `x in p.tags` procura em um `Set`, um `List` e um `Bag`, e `has_key(p.titles, k)` consulta um `Map`; `count(p.tags)` conta itens ou entradas. Coleções não são comparadas com `==`, nem usadas para ordenar ou agrupar.

No PostgreSQL, as pesquisas são `@>` e `?`, que um índice GIN atende ([índices](types-and-constraints.md#índices)):

```goodbql
entity Product {
  id: Int @primary
  tags: Set<String> @postgres::index(using: "gin")
  titles: Map<String, String> @postgres::index(using: "gin")
}
```

Uma coleção [lida de uma entidade](references-and-collections.md#lidas-de-uma-entidade) é lida e pesquisada da mesma forma, e é gravada através daquela entidade.

### Um item de um Map

`map[key]` é o item da chave, em `select`, `where` e `let`. Pode não haver nenhum, então ele é **sempre opcional**:

<!-- example:uses product_values -->
```goql
query titled(locale: String) {
  from p in Product
  let title = p.titles[locale]
  where title is not null
  select p { id; title = title }
}
```

- A chave é qualquer expressão do tipo da chave do map. Um literal de outro tipo não faz build.
- Em um map de valores, o item é o valor. Em um [map de entidades](references-and-collections.md#coleções), é a entidade: `p.titles[locale]?.text`, `title = p.titles[locale] { text }` em um shape, ou ela inteira.
- As regras de opcionalidade se aplicam: `?.` alcança um membro, e `is null` ou `is not null` pergunta se há um item.
- Um item de um map de entidades é lido com um join no dono e na chave, que o índice da chave unique atende. Citar o mesmo item mais de uma vez o lê uma vez só.
- Só um `Map` tem itens por chave. Um `List`, um `Set` e um `Bag` recusam `[…]` (`ORM405`): a posição de um elemento de um `List` seria ambígua, já que o index dele pode ter buracos.

## Coleções com tabela própria

[Uma coleção com `table`](references-and-collections.md#coleções-com-tabela-própria) é gravada com as grafias acima: `=`, `+=`, `-=`, `p.titles[key] = value` e `p.titles -= key`. Um `record` e as coleções dele são tipos de parâmetro.

<!-- example:goql
record Address {
  street: String;
  zip: String?;
}

entity Customer {
  id: Long @primary;
  addresses: List<Address>(table: "customer_addresses");
}
-->
```goql
mutation move_in(id: Long, address: Address) {
  update Customer c where c.id == id set { c.addresses += address }
}

query living_at(zip: String) {
  from c in Customer
  where any(from a in c.addresses where a.zip == zip)
  select c { id; addresses: { street; zip } }
}
```

- Um comando que altera uma tabela dessas executa várias instruções em **uma única transação**: a dele, ou a da sessão ou do bloco [`atomic`](sessions-and-transactions.md#tudo-ou-nada-atomic) que o contém. A primeira bloqueia as linhas do dono, para que dois appends em um mesmo `List` permaneçam ambos. No PostgreSQL, as instruções sobre os itens de todos os donos são uma única ida ao banco.
- `=` apaga os itens que não estão na nova coleção e insere ou atualiza os demais.
- Duas chaves de um `Map` que são armazenadas como uma só (uma data e hora ou um horário, até o microssegundo) lançam antes de gravar qualquer coisa.
- `+=` acrescenta o que um `Set` não tem e anexa a um `List` depois da maior posição dele. `-=` remove todo item igual, comparando todos os membros de um `record`; as posições mantêm o buraco.
- Quando o dono tem `@concurrency`, o comando soma 1 à versão dele, tenha um item mudado ou não.
- O resultado de um `update` é o número de linhas do dono que ele encontrou.
- A chave de um dono que tem itens não pode mudar: a chave estrangeira dos itens a recusa, como a de uma referência.
- Um `insert` pode atribuir uma coleção inteira, e deixa vazio o que não atribui. `+=`, `-=`, `[key]` e `else update` com uma atribuição dessas falham no build.
- `any`, `all`, `count`, `in` e `has_key` leem as linhas do dono. Dentro de `from a in c.addresses`, `a` é o valor, ou o item de um `record` com os seus membros.

## Funções do banco de dados

Uma [função declarada](custom-types-and-database-features.md#funções-do-banco-de-dados) é chamada pelo nome no módulo dela, e como `module.name` a partir de outro (`module::name` é `ORM105`). Uma chamada é uma expressão do tipo declarado, em qualquer lugar onde caiba uma expressão: `where`, `select`, `order by`, `let`, `join … on`, agregações, shapes, os valores de um `insert` ou de um `update` e como argumento de outra chamada.

<!-- example:goql
function unaccent(value: String): String = "public.unaccent";

entity User {
  id: Uuid @primary;
  name: String;
}
-->
```goql
query by_name(name: String) {
  from u in User
  where unaccent(u.name) == unaccent(name)
  order by unaccent(u.name)
  select { u.id; plain = unaccent(u.name) }
}
```

Um argumento é convertido para o tipo do parâmetro como o C# converte sem cast, e um que pode ser null só vai para um parâmetro com `?` (`ORM373`). Valores do chamador são vinculados, nunca escritos dentro do SQL.

Uma query também pode selecionar chamadas sem `from`, e dá uma linha: `select f(…)` dá o valor, e `select { a = f(…); … }` um record `{Unit}Result`. O método dela retorna um `ValueTask`, como o de toda query sem `from`: veja [Vários resultados sem `from`](shapes-joins-and-subqueries.md#vários-resultados-sem-from). Uma função é declarada para dar um valor. Uma que dá várias linhas no banco (`RETURNS SETOF`), ou nenhuma, faz uma query dessas lançar `InvalidOperationException`: leia as linhas dela com uma [instrução própria](#sql-próprio).

<!-- example:goql
function next_number_of(seq: String): Long = "public.next_number_of";
-->
```goql
query next_number(seq: String) {
  select next_number_of(seq)
}
```

Em uma query sobre linhas, quantas vezes o banco chama uma função é decisão dele, então uma que dá outro resultado a cada vez, como o próximo número de uma sequence, pode dar um número para todas as linhas em um banco e um para cada no outro. Chame-a em um `insert`, ou em uma query sem `from`.

Um parâmetro ou um resultado pode nomear o tipo PostgreSQL do seu valor, para que uma coluna desse tipo seja passada como está e todo o resto sofra cast para ele: veja [tipos de coluna de uma função](custom-types-and-database-features.md#tipos-de-coluna-de-uma-função).

Um `@check` não chama uma função declarada (`ORM374`): o banco exige ali que ela dê o mesmo resultado sempre, o que a declaração não diz. Ele chama [algumas da linguagem](types-and-constraints.md#check-constraints). Um `@default` pode chamar uma, com literais como argumentos: veja [um default dado por uma função](schema-basics.md#um-default-dado-por-uma-função).

## Funções com corpo

Um cálculo que várias units repetem pode ter um nome. Uma função com um corpo entre chaves é escrita em GoodbQL, no nível de um módulo:

<!-- example:goql
entity Order {
  id: Int @primary
  total: Decimal
  discount: Decimal?
  rate: Decimal
}
-->
```goql
function net(total: Decimal, discount: Decimal?) {
  total - (discount ?? 0)
}

function net_with_tax(total: Decimal, discount: Decimal?, rate: Decimal): Decimal {
  let base = net(total, discount)
  base + base * rate
}

query totals() {
  from o in Order
  where net(o.total, o.discount) > 100
  select { o.id; net = net(o.total, o.discount); taxed = net_with_tax(o.total, o.discount, o.rate) }
}
```

**O build escreve o corpo onde a função é chamada**: `net(o.total, o.discount)` é `o.total - COALESCE(o.discount, 0)` no SQL. O banco não tem essa função, nenhuma migration a menciona, o SQLite também a tem, e um índice sobre o que o corpo lê continua atendendo um `where` que a chama.

- `=` nomeia uma função do banco, e `{ }` é um corpo: qualquer número de `let`, e então uma expressão, que é o resultado. Não há `return`.
- O tipo do resultado pode ser omitido, e então é o do corpo, com `?` quando o corpo pode ser null. O hover o mostra. Onde ele é escrito, o corpo precisa ser desse tipo (`ORM702`).
- Um corpo significa o mesmo em toda chamada: onde ele pode ser null por causa de um parâmetro com `?`, o resultado é opcional mesmo para um argumento que está sempre lá, e uma função cujo parâmetro não tem `?` dá um que não é.
- Um parâmetro é um tipo de valor, com `?` onde aceita null. Coleções e `@postgres::column_type` são de funções do banco (`ORM370`). Um `scalar` não é de nenhuma das duas: escreva o tipo que ele estende, `at: DateTime` para um `scalar Instant extending DateTime`, que aceita os valores do scalar como eles são. Um resultado é então desse tipo, também no C#.
- Ela é chamada onde uma função do banco é, em queries e mutations, como `module.name` a partir de outro módulo e a partir de outros corpos. O banco guarda o que está em um `check`, uma `policy`, uma `view`, um índice ou um `@default`, e nenhum deles chama uma (`ORM374`, `ORM508`, `ORM156`). Escreva a expressão na view, ou chame a função na query que a lê.
- Um corpo só calcula: ele não lê nenhuma query, não agrega linhas e não lê nenhum valor `session.` (`ORM700`). Passe-os a ele como argumentos.
- Uma função não chama a si mesma, diretamente ou através de outras (`ORM701`, com o caminho), e aquilo em que uma chamada se transforma tem um limite de tamanho (`ORM704`).

Um argumento é um valor só, por mais vezes que o corpo o leia. Um que só chama funções [`@pure`](custom-types-and-database-features.md#uma-função-pura) é escrito em cada lugar em que o corpo o lê, como `a + b` é: onde o corpo o lê duas vezes, são duas chamadas para cada linha, e `let t = tax(s.amount)` faz delas uma só. Um que pode ser outro valor a cada vez que é calculado, como o que outra função do banco dá, é calculado uma vez para cada linha, antes da cláusula que faz a chamada. Onde não há lugar para isso, é `ORM703`: em uma mutation, em uma query entre parênteses, depois de um `group`, no `on` de um `join`, nas chaves de um `group` ou de um `pick`, onde ele lê a linha de um `join`, ou um `let` que é calculado uma vez, de antes de um `pick`, ou de antes de uma página (`skip`, `take`) seguida por outra cláusula, em uma cláusula com `when`, e em um lado de `? :`, `??`, `&&` ou `||` que não é sempre calculado. Dê um nome a ele com um `let` da query antes, ou passe-o como um parâmetro da unit. Um argumento que o corpo não lê segue as mesmas regras, e não está no SQL; tampouco está um `let` que só argumentos assim citam.

## Membros calculados de um tipo

Um cálculo sobre um único valor pode ser um membro do tipo dele. Uma `extension`, no nível de um módulo, nomeia o tipo, e cada membro é uma [função com corpo](#funções-com-corpo) cujo argumento é `this`:

<!-- example:goql
entity Order {
  id: Int @primary
  day: Date
  due: Date?
  contact: Email
}
-->
```goql
scalar Email extending String

extension Date {
  quarter: Int { (this.month + 2) / 3 }
  half_year {
    let quarter = this.quarter
    quarter > 2 ? 2 : 1
  }
}

extension Email {
  is_internal { ends_with(this, "@example.com") }
}

query of_a_quarter(asked: Date) {
  from o in Order
  where o.day.quarter == asked.quarter && !o.contact.is_internal
  select { o.id; o.day.quarter; due_in = o.due?.quarter }
}
```

**O build escreve o corpo onde o membro é lido**: `o.day.quarter` é `(mês de o.day + 2) / 3` no SQL. Ele não é uma coluna, e o banco e as migrations só sabem dele onde há um [índice sobre ele](types-and-constraints.md#um-índice-sobre-um-membro-calculado).

- O tipo é um tipo de valor, ou um `scalar` do módulo ou de outro (`module.Email`). Os membros de `String` são também os de cada `scalar` sobre ele; os membros de um `scalar` são só dos valores dele. Coleções e records não têm nenhum (`ORM370`). O parâmetro e o resultado de uma função são do tipo que está sob um `scalar`, e por isso têm só os membros desse tipo. Para uma entidade, um trait ou uma view, veja [abaixo](#membros-calculados-de-uma-linha).
- O tipo do resultado pode ser omitido, como em uma função. Um membro não recebe parâmetros: para isso, escreva uma função.
- Uma `extension` serve o projeto inteiro, seja qual for o módulo que a declara.
- Ele é lido em queries e mutations, de qualquer coisa que tenha o tipo: um membro, um parâmetro, um `let`, uma chave de um grupo, um resultado. `select { o.day.quarter }` dá ao campo o nome `quarter`. O que o banco guarda não lê nenhum, e diz isso: uma `view` (`ORM374`), um `check`, uma `policy` e o `where:` de um índice.
- Um membro de um valor ausente é ausente, seja o que for que o corpo daria para ele: `o.due?.quarter` é null onde `due` é, e também é null um membro cujo corpo é `this == "" ? 1 : 2`.
- Um corpo só calcula (`ORM700`), e não lê a si mesmo (`ORM701`). Um valor que pode ser outro a cada vez é calculado uma vez, ou é `ORM703`, como um argumento; um membro que só chama funções [`@pure`](custom-types-and-database-features.md#uma-função-pura) é escrito em cada lugar em que é lido, como uma chamada assim é.
- Um literal de um corpo é escrito no SQL, e não é um parâmetro dele.
- Um membro tem um nome que nada mais do tipo tem (`ORM371`): nem outro membro, em qualquer `extension`; nem o que o tipo tem por si mesmo, como `year` de um `Date`; nem uma função do módulo ou da linguagem que recebe só aquele tipo, como `length` de um `String` e `hours` de um `Int`. Onde dois módulos declaram um `scalar` com o mesmo nome, nenhum dos dois é estendido (`ORM370`).

### Membros calculados de uma linha

Uma `extension` de uma entidade, de um `trait` ou de uma `view` dá um membro a cada linha. O que estende um `trait` ou uma `abstract entity` é de toda entidade que o tem:

<!-- example:goql
abstract entity Person {
  first: String
  last: String
}
entity Customer extending Person {
  id: Int @primary
}
entity Seller extending Person {
  id: Int @primary
}
-->
```goql
entity Sale {
  id: Int @primary
  total: Decimal
  discount: Decimal?
  customer: Customer
  seller: Seller?
}

extension Person {
  full_name: String { this.first + " " + this.last }
}

extension Sale {
  net: Decimal { this.total - (this.discount ?? 0) }
}

query large_sales(least: Decimal) {
  from s in Sale
  where s.net >= least
  order by s.customer.full_name
  select s { id; net; customer = s.customer.full_name; seller = s.seller.full_name }
}
```

`s.net` é `total - coalesce(discount, 0)` no SQL, e por isso as duas queries, a do membro e a escrita à mão, são a mesma. Vale o que foi dito acima, e também:

- **Ele não é uma coluna.** `select s` não o traz e o tipo em C# não o tem: nomeie-o em uma lista ou em um shape, como `net` aqui, e o resultado o terá. `insert`, `set` e `returning` o recusam (`ORM374`): leia-o em uma query. Com `@stored` depois do nome, a tabela [o guarda em uma coluna](types-and-constraints.md#um-membro-calculado-que-a-tabela-guarda), e tudo o que é dito aqui continua igual.
- `this` é a linha, e o corpo lê o que a própria linha guarda: os membros dela, a chave de uma referência (`this.customer.id`) e os outros membros calculados dela. `this.customer.first` seria um join que a query não mostra, e uma coleção ou uma query seria outro (`ORM700`): leia isso na query, onde `s.customer.full_name` faz o join que `s.customer.first` faz.
- Por uma referência que pode faltar ele é nulo onde a linha falta, seja qual for o valor que o corpo daria. O alias de um `left join` é lido com `?.`, como para uma coluna.
- Ele é lido onde uma função com corpo é chamada: `where`, `order by`, `group by`, `let`, uma agregação, um shape, uma query nomeada, o `where` de um `update` ou `delete`, e o valor de um `set`. Um `check`, uma `policy`, o `where:` de um `unique` e a query de uma `view` não leem nenhum (`ORM374`). Uma `view` pode ser ela mesma estendida.
- Uma policy da entidade vale como sempre: o banco a aplica às linhas, antes de o membro ser calculado.
- O nome dele não é o de nenhum membro da linha, na entidade ou no que ela estende (`ORM371`, nos dois lugares). Dois traits de uma mesma entidade que recebem o mesmo nome também têm esse erro. Uma função pode ter o mesmo nome.

## SQL próprio

Para o que o GoodbQL ainda não diz, como uma query recursiva ou uma variável de sessão, uma sessão executa SQL que você escreve, com um resultado tipado e na mesma transação das units. **O build não verifica esse SQL**: um erro nele, ou uma coluna lida como outro tipo, é um erro na execução. É o SQL de um banco só, então mantenha-o junto do código que sabe qual banco ele tem.

- `session.QueryAsync(new CompiledQuery<T>(statement, row => …))` dá as linhas. `row.GetValue<T>(i)` lê a coluna na posição `i`, a partir de 0, e `row.IsNull(i)` diz se ela é NULL; leia uma coluna opcional só depois de perguntar.
- `session.ExecuteWriteAsync(statement)` executa uma instrução que altera linhas e dá quantas ela alterou.
- `new SqlStatement(sql, parameters => parameters.Write(1, value))` carrega os valores, que nunca são escritos dentro do SQL. O primeiro parâmetro é 1. O PostgreSQL o escreve `$1`, `$2`, …; no SQLite, escreva `@p1`, `@p2`, …, que são os nomes que o provider dele vincula.

Isto percorre uma árvore de categorias no PostgreSQL, o que exige uma query recursiva:

```csharp
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

public sealed record Category(int Id, string? Note);

public static class CategoryTree
{
    private const string Subtree = """
        WITH RECURSIVE subtree AS (
            SELECT id, note FROM categories WHERE id = $1
            UNION ALL
            SELECT c.id, c.note FROM categories c JOIN subtree s ON c.parent_id = s.id
        )
        SELECT id, note FROM subtree ORDER BY id
        """;

    private const string Hide = """
        WITH RECURSIVE subtree AS (
            SELECT id FROM categories WHERE id = $1
            UNION ALL
            SELECT c.id FROM categories c JOIN subtree s ON c.parent_id = s.id
        )
        UPDATE categories SET hidden_by = $2 WHERE id IN (SELECT id FROM subtree)
        """;

    extension(ISession session)
    {
        public IAsyncEnumerable<Category> CategoriesUnder(int root) =>
            session.QueryAsync(new CompiledQuery<Category>(
                new SqlStatement(Subtree, parameters => parameters.Write(1, root)),
                static row => new Category(row.GetValue<int>(0), row.IsNull(1) ? null : row.GetValue<string>(1))));

        public ValueTask<int> HideCategoriesUnder(int root, string editor) =>
            session.ExecuteWriteAsync(new SqlStatement(
                Hide,
                parameters =>
                {
                    parameters.Write(1, root);
                    parameters.Write(2, editor);
                }));
    }
}
```

As instruções participam da transação da sessão, como as units:

```csharp
await using var transaction = await session.BeginTransactionAsync();

var under = await session.CategoriesUnder(1).ToListAsync();
var hidden = await session.HideCategoriesUnder(1, "editor-1");

await transaction.CommitAsync();
```

Uma query só roda quando é lida, e uma chamada de uma sessão termina antes de a próxima começar: aqui o `ToListAsync` lê todas as linhas antes de `HideCategoriesUnder` rodar.

## Nomes de units

O build também recusa, na linha que o escreve, um nome que o banco ou o C# não conseguem aceitar:

| Código | Caso |
| --- | --- |
| `ORM028` | Dois membros de um resultado, shape, lista de `returning` ou entidade com um mesmo nome em C#, como `a_b` e `aB` |
| `ORM115` | Um membro ou unit cujo nome não deixa nenhum nome em C# (`_`), é um que um record já tem (`equals`, `get_type`, `clone`) ou é o nome do tipo que o contém. Os membros de um tipo que `into` cita só precisam de um nome em C# |
| `ORM116` | Uma coluna chamada `ctid`, `xmin`, `xmax`, `cmin`, `cmax` ou `tableoid`, que o PostgreSQL adiciona a toda tabela |
| `ORM131` | Dois tipos de um namespace com o mesmo nome: uma entidade, o `<Entity>Binding` dela, `<Module>Queries`, `<Module>Commands`, a struct de um grupo, `<Module>SessionValues` onde o módulo declara um valor de `session`, um `record` e os records de resultados e shapes (`<Unit>Result` e `<Unit>Result<Reference>` para um shape aninhado) |
| `ORM150` | `select one` ou `returning one` de um único membro opcional |

Uma entidade é uma classe com o próprio nome, então um nome que o C# reserva (`class`, `int`, `event`, `record`, `file`, `var` e semelhantes) é `ORM115`, assim como `Equals` e `GetHashCode` para uma entidade com chave primária.

Um parâmetro ou um binding `with` pode ser uma keyword do C# ou um nome que o código gerado usa, mas não um que comece com `__` (`ORM117`). Os nomes de uma unit diferem entre si, já que compartilham um escopo: um parâmetro ou binding com o nome de um anterior é `ORM130`. Uma unit com um parâmetro ou binding chamado `cancellationToken` recebe o token dela como `__cancellationToken`.

Um membro de entidade, ou uma referência a uma entidade, mantém a coluna quando é renomeado: `version: Int @column("xmin_value")`. Para uma renomeação dessas, o `migration create` escreve um `todo` com o `rename` em um comentário: remova o comentário, e a coluna fica como está ([migrations](migrations.md#os-arquivos)).

## Formas removidas

| Removido | Escreva no lugar |
| --- | --- |
| `from User u` | `from u in User` |
| `@email` | `email` |
| `asc`, `desc` | `ascending`, `descending` |
| `orderby` | `order by` |
| `limit`, `offset` | `take`, `skip` |
| `and`, `or`, `not x` | `&&`, `\|\|`, `!` |
| `= …;`, `.email`, `:=` | blocos delimitados por chaves, `u.email`, `=` |
| `on conflict (…) update \| ignore \| keep` | `matched by … { … } else update \| discard \| keep` |
| `c.orders.Count()`, `c.orders.Sum(o => o.total)` | `count(c.orders)`, `sum(from o in c.orders select o.total)` |
| `select a { id, title }` (vírgula dentro de `{ … }`) | `select a { id; title }` ou um item por linha |

Palavras que se escrevem separadas são recusadas quando juntas, em qualquer combinação de maiúsculas e minúsculas, com a grafia a usar: `orderby` (`order by`), `orderByDescending` (`order by … descending`), `thenby` e `thenByDescending` (`order by a, b`), `matchedby` (`matched by`), `notin` (`not in`), `isnull`, `isnot` e `isnotnull` (`is null`, `is not`, `is not null`). O erro é `ORM020`. Como nomes, essas palavras continuam livres.

Veja a [nota de migração](../../../tooling/docs/migration-016-predicates.md) (em inglês).
