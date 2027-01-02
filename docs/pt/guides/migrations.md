# Migrations

Este guia vai de uma pasta vazia até a segunda migration de um banco PostgreSQL, e depois diz como a ferramenta `goodb`
se comporta.

Você precisa do SDK do .NET 10 e do Docker (para o banco deste guia). A ferramenta `goodb` roda no .NET mais novo da
máquina, então ela também aceita um projeto para o .NET 11. O Goodb é um software **alpha**, de pré-lançamento: a
linguagem e a API ainda mudam entre versões.

## Da pasta vazia à segunda migration

### 1. A ferramenta

Instale o `Goodb.Tool` a partir do nuget.org como pré-lançamento:

```bash
dotnet tool install --global Goodb.Tool --prerelease
```

O SDK do .NET diz qual pasta acrescentar ao `PATH` quando a pasta das ferramentas globais ainda não está nele. Mantenha
o `Goodb.Tool` na mesma versão dos pacotes do Goodb referenciados pelo seu projeto; quem contribui e testa mudanças
locais pode empacotá-lo a partir do código-fonte
([Contribuir](../../contributing/index.md#packing-from-sources), em inglês).

### 2. Um projeto com um schema

```bash
mkdir workshop
cd workshop
dotnet new console -o Planner
cd Planner
mkdir schema
dotnet add package Goodb.Abstractions --prerelease
dotnet add package Goodb.SourceGeneration --prerelease
```

Um programa que consulta o banco referencia um provider no lugar, como `Goodb.Provider.PostgreSql` ou
`Goodb.Provider.Sqlite`, que traz `Goodb.Abstractions` e `Goodb.SourceGeneration` de forma transitiva
([primeiros passos](../getting-started.md)). Migrations não precisam de um pacote de provider no projeto.

Diga em qual banco o schema roda, em um `<PropertyGroup>` de `Planner.csproj`
([o que isso exige](custom-types-and-database-features.md#os-bancos-de-um-projeto)):

```xml
<GoodbDatabases>PostgreSql</GoodbDatabases>
```

Escreva `schema/planner.goql`:

```goql
module planner

entity Task {
  id: Int @primary
  title: String
}
```

### 3. Um banco de dados

```bash
docker run -d --name planner-db -e POSTGRES_PASSWORD=secret -p 5432:5432 postgres:17-alpine
export GOODB_DB="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=secret"
```

A ferramenta pega a connection string de `--connection` ou de `GOODB_DB`. Espere alguns segundos para o banco iniciar.

### 4. A primeira migration

```bash
goodb migration create --name init
goodb migration apply
goodb migration status
```

O `create` faz o build do projeto e grava `migrations/0001_init.goml` e `migrations/migrations.lock`:

```goml
create module planner

create entity Task {
  id: Int @primary
  title: String
}
```

O `apply` responde `Applied: 0001_init`; o `status` responde `State: UpToDate`. Mantenha a pasta `migrations` no
controle de versão.

### 5. A segunda migration

Altere `schema/planner.goql`, acrescentando um membro opcional:

```goql
module planner

entity Task {
  id: Int @primary
  title: String
  done: Bool?
}
```

```bash
goodb migration status
```

```text
State: Drift
Drift: 'goodb migration create' would write:
  module planner
  alter entity Task {
    add done: Bool?
  }
```

```bash
goodb migration create --name add_done
goodb migration script --provider postgres --from 2
goodb migration apply
goodb migration status
```

O `create` grava `migrations/0002_add_done.goml`; o `script` imprime o SQL dela sem tocar no banco; o `apply` a executa,
e o `status` responde `State: UpToDate`.

Para jogar fora o banco deste guia: `docker rm -f planner-db`. Para remover a ferramenta:
`dotnet tool uninstall --global Goodb.Tool`.

## Os comandos

| Comando | O que faz | Lê | Precisa de um banco |
| --- | --- | --- | --- |
| `create [--name n] [--empty]` | Grava a próxima migration e a linha dela no lock | O projeto e os arquivos | Não |
| `apply [--allow-destructive]` | Executa o que está pendente | Os arquivos | Sim |
| `status [--check] [--strict]` | Diz `UpToDate`, ou cada um de `Pending`, `Drift` e `Diverged` que se aplica | Os arquivos, e o projeto para o drift | Para pendentes e divergentes |
| `script --provider p [--from n] [--to n] [--allow-destructive]` | Grava o SQL para `postgres` ou `sqlite` | Os arquivos | Não |
| `rebase [--onto ref] [--move name]` | Numera as migrations de uma branch depois das de outra | Os arquivos e o Git | Não |
| `lock` | Grava no lock os hashes dos arquivos e as linhas dos arquivos acrescentados depois do último | Os arquivos | Não |
| `baseline [--through n]` | Registra como aplicadas, para um banco que já tem as tabelas | Os arquivos | Sim |
| `mark <number or name> --applied \| --forget` | Registra, ou esquece, uma migration sem executá-la | Os arquivos | Sim |
| `mark --converted [--accept a,b]` | Registra de novo os [arquivos convertidos](#atualizando-a-sintaxe-em-migrations-aplicadas) | Os arquivos | Sim |

Todo comando é `goodb migration …` e aceita `--migrations-dir`. `apply`, `status`, `script`, `baseline` e `mark` aceitam
`--history-schema`. Uma máquina que faz o deploy precisa da pasta `migrations` e da ferramenta, não do código-fonte.
Um comando que uma mensagem manda executar repete os dois como foram passados. Ele não repete `--connection`.

`apply`, `status`, `baseline` e `mark` funcionam no PostgreSQL e no SQLite, distinguidos pela connection string
(`Data Source=app.db` é SQLite).

No PostgreSQL, um comando de uma migration leva o tempo que precisar. Coloque `Command Timeout=…`, em segundos, na
connection string para limitá-lo, e interrompa o `apply` (Ctrl+C) para pará-lo.

### Encontrando o projeto

```bash
goodb migration create --project ../Planner
goodb migration create --project Planner/Planner.csproj --configuration Release
goodb migration create --no-build
goodb migration baseline --project ../Planner --no-build
```

- Sem `--project`, a ferramenta lê o único `.csproj` da pasta atual.
- Ela faz o build do projeto primeiro, onde precisa do schema. Com `--no-build`, lê o que um build anterior deixou: passe o mesmo
  `--configuration` e o mesmo `--framework` daquele build, e lembre que um schema alterado depois dele não é visto. Para
  executar vários comandos `goodb` ao mesmo tempo sobre um projeto, faça o build do projeto uma vez antes e passe
  `--no-build` a cada comando, para que builds concorrentes não disputem os mesmos arquivos de saída.
- Todo comando aceita as quatro opções. O `create` e o `status` fazem o build do projeto, e o `apply` faz quando uma delas é
  passada, pelas funções que o projeto declara. Os outros só perguntam ao projeto para quais bancos ele é
  (`GoodbDatabases`) e nunca fazem o build dele, com ou sem `--no-build`.
- Depois de atualizar os pacotes do Goodb, faça o build do projeto de novo antes de usar `--no-build`. Quando uma versão
  anterior o construiu, a ferramenta o recusa e diz qual versão era. Um projeto mais antigo que ele referencia é citado
  quando não pode ser carregado.
- Um projeto com vários target frameworks precisa de `--framework`.
- Quando o build falha, a ferramenta mostra os erros dele e termina com o código de saída do build.

A ferramenta carrega o assembly do projeto e executa os module initializers dele, que registram o schema e o texto dos
arquivos `.goql`. Ela não executa o ponto de entrada do programa. Os module initializers que você escreveu também são
executados.

### Schemas em bibliotecas

O schema do projeto e o de cada projeto e pacote que ele referencia, direta ou indiretamente, somam-se em um schema só,
então entidades podem estar em uma biblioteca. Cada tabela precisa ser declarada por um assembly só. O schema de um
projeto referenciado com `Private="false"`, que o build não copia, não é lido. Os assemblies precisam ser construídos
com um mesmo `GoodbNamingConvention`: uma pasta de migrations tem um, e uma mistura é `ORM234`.

### Onde ficam as migrations

`--migrations-dir` é relativo à **pasta atual**, também quando `--project` indica outra, e é `migrations` por padrão.
Assim, todo comando encontra a mesma pasta a partir do mesmo lugar, com ou sem projeto. Execute a ferramenta a partir da
pasta que contém `migrations`, ou indique a pasta. O build de um projeto confere os arquivos da própria pasta
`migrations`.

## Os arquivos

`migrations/0001_init.goml`, `0002_add_done.goml`, …, numerados sem buracos, e `migrations.lock`, com uma linha por
arquivo. O `create` escreve o que consegue na Goodb Migration Language (`.goml`), e você edita conforme precisar:

- `keep` para um membro, uma entidade ou um módulo que saiu do schema: os dados ficam. `drop` os apaga, e o `apply` então
  pede `--allow-destructive`.
- Um `rename` não é adivinhado. O `create` escreve um `add` e um `keep`, com o `rename` em um comentário. O único que ele
  escreve é o de [um membro que virou relação](#um-membro-que-vira-relação), em que a coluna é a mesma.
- `todo` onde só você sabe a resposta, como o valor de um membro obrigatório para as linhas que já existem. O build, o
  `apply` e o `script` recusam o arquivo (`ORM237`) até que ele seja substituído.
- `declare { … } run { … }` para uma mudança que não dá para escrever, como outro tipo ou outra chave, ou uma já feita à
  mão. Onde ela muda o tipo ou o tamanho de uma coluna, o comentário acima cita cada coluna que passa a ter o tipo novo,
  para cada banco: as cópias em referências, em tabelas de coleção e no que se refere a essas são alteradas só pelo seu
  SQL.

Depois de editar um arquivo, execute `goodb migration lock`. Um hash desatualizado é um aviso (`ORM235`). O que protege
uma migration **aplicada** é o hash no histórico do banco: uma alterada é recusada (`ORM240`).

Uma atualização de sintaxe incompatível reescreve também os arquivos aplicados: veja
[Atualizando a sintaxe em migrations aplicadas](#atualizando-a-sintaxe-em-migrations-aplicadas).

`CRLF` e `LF` são iguais para o hash e para o `create`, então um checkout com outras quebras de linha não é uma mudança.
O texto de uma migration aplicada mantém as quebras de linha do arquivo, e o aviso `ORM530` diz quando elas estão dentro
de um texto.

`migration create --empty --name fill_titles` grava um arquivo com o próximo número, para ser escrito à mão. Para um
arquivo que você mesmo criou, com o próximo número no nome, o `goodb migration lock` acrescenta a linha.

## Entidades externas

Uma migration declara uma [entidade externa](custom-types-and-database-features.md#entidades-externas) com um comando que
não faz nada no banco. O replay precisa dele, já que uma referência à entidade toma o tipo da chave dela.

<!-- example:goml
create module platform;
-->
```goml
external entity platform.Operator {
  id: Uuid @primary
  name: String
}
```

- O `create` o escreve quando uma entidade externa é nova ou mudou. A entidade inteira é escrita de novo, não um `alter`.
- Uma cuja **chave muda** é escrita logo antes do `declare` que dá às referências a ela as colunas novas. Não escreva
  nenhum outro comando entre os dois: ele criaria as chaves estrangeiras antes de as colunas delas existirem.
- Uma referência a ela que sai na mesma migration, ou uma entidade que tem uma, é escrita **antes** da entidade externa:
  `keep` e `drop` pegam as colunas da chave que está declarada naquele ponto. Onde o `create` não consegue fazer isso, como
  com uma referência na chave primária da própria entidade, ou uma entidade à qual outra coisa se refere até mais tarde,
  são necessárias duas migrations. Ele escreve o que sai, e um `todo` no lugar da chave nova: tire o `todo`, e rode o
  `create` de novo para a chave. As referências a essa entidade que são novas, ou que ficam, vêm com a chave dela. Onde nem
  isso é possível, o `create` recusa: primeiro tire do schema o que sai, rode o `create`, e depois mude a chave.
- **Nem `external` nem `adopt` mudam uma coluna**, e uma chave que só fica mais larga, como de `Int` para `Long`, também é uma chave
  nova aqui. Por isso vale o mesmo para uma entidade que é adotada com uma chave mais larga, e para uma referência a uma entidade do
  projeto cuja própria chave tem uma referência à externa.
- Uma referência que **fica** enquanto uma chave dessas fica mais larga tem uma coluna sua, que nada alarga. O `create` declara a referência
  de novo em um `declare`, e o comentário dele lista cada coluna com o tipo novo. Escreva o SQL: no PostgreSQL
  `ALTER TABLE … ALTER COLUMN … TYPE bigint`, e no SQLite, onde um `Int` e um `Long` são um tipo só, `sqlite::sql { SELECT 1; }`.
- Uma entidade **mantida** que volta **sem uma referência** cujo alvo, a essa altura, tem outras colunas de chave não pode
  ser restaurada sobre elas. O `create` diz isso em um `todo`: escreva `alter entity X { drop reference }`, que apaga a
  coluna mantida, ou traga a entidade de volta com a referência. Uma que está na chave primária da entidade sai em um
  `declare`, cujo SQL remove a chave junto.
- Uma entidade que **vira externa** é escrita do mesmo jeito. A tabela fica, e as migrations deixam de gerenciá-la.
- Uma entidade **mantida** que volta como externa não precisa de `restore entity`: o comando a traz de volta e não
  executa nada.
- `drop entity` de uma entidade externa a esquece, e não precisa de `--allow-destructive`.
- Uma entidade externa que **vira gerenciada** é escrita como `adopt entity module.Name { … }`. Ele não executa nada:
  como um `baseline`, diz que o banco tem o que ele diz. Uma constraint que a tabela não tem não é criada. A policy dela
  é escrita depois, em um `alter entity` que a cria:
  [assumindo uma tabela com row level security](existing-databases.md#assumindo-uma-tabela-com-row-level-security). Um
  [índice](types-and-constraints.md#índices) que a declaração externa não tinha também é escrito depois, em um
  `alter entity` que o cria. Se a tabela já o tem, escreva [`adopt`](#adotando-um-índice) no lugar daquele `add`.

`apply`, `status` e `baseline` olham o banco para cada entidade externa: a tabela,
cada coluna declarada, o tipo dela, e um default onde o membro tem `@default` ou `@generated`. Uma diferença é `ORM436`:
`apply` e `baseline` recusam e a citam, e o `status` a relata. Nulabilidade e constraints não são comparadas. Um domain é
comparado como o tipo por baixo dele. Um membro com `@postgres::column_type` aceita só aquele tipo; outro `String` aceita
`text` e `character varying` no PostgreSQL. O SQLite é comparado pela afinidade do tipo declarado. Uma tabela que uma
migration pendente deste projeto cria, e que uma posterior declara externa, não é procurada.

O `apply` pergunta antes de a primeira migration ser executada, para que nada seja aplicado quando falta alguma coisa. Há uma
exceção: onde uma migration pendente **anterior à que a declara** tem um bloco `sql` para este banco, esse SQL pode criar a
tabela. Nesse caso, o `apply` pergunta logo antes da migration que a declara, e uma diferença interrompe a execução ali: os
arquivos anteriores ficam aplicados e registrados, como em qualquer outro erro, nada daquele arquivo é executado, e a
mensagem o cita. Corrija a declaração, cujo arquivo pode ser editado enquanto não está aplicado. Ou escreva em um arquivo
novo o SQL que falta, coloque a declaração depois dele com `goodb migration rebase --move <name>`, e aplique de novo. Um
script pergunta o mesmo: na primeira migration dele o que o `apply` pergunta antes de tudo, e em cada migration o que
aquela declara. Em uma `without transaction`, isso não interrompe nada em uma ferramenta que continua depois de um erro,
então execute-o com `psql -v ON_ERROR_STOP=1`.

Uma que é **declarada mais de uma vez** é perguntada a cada declaração, pela mesma regra. A última é perguntada por
inteiro. O banco pode já ter passado de uma anterior, então aquela recusa só o que a última também recusaria: que não há
nada ali, que o que há não é de nenhum dos dois tipos, ou que uma coluna presente nas duas não é como nenhuma delas diz. Uma
coluna que a última não declara não é procurada, e nada é procurado quando a última dá outro nome e o banco tem o que
se encaixa sob ele.

- O SQL que derruba o que é externo e o cria de novo vai em **um** só arquivo. Em dois, uma execução que para entre eles não
  deixa nada para encontrar, e o próximo `apply` recusa antes de qualquer coisa ser executada, já que aquilo já está
  declarado. Então crie-o à mão, e aplique de novo.
- Só um bloco `sql` é esperado. Um `create extension` pendente que cria uma tabela ou uma view não é: coloque a extensão no
  banco antes, ou um bloco `sql` que a cria em um arquivo anterior à declaração.

## Views

Uma [view](queries.md#views) é escrita inteira, como o schema a tem. O `create` escreve `create view` para uma nova,
`alter view` quando a query ou o nome no banco mudou, e `drop view` para uma que saiu. Outra disposição da mesma query não
é uma mudança.

<!-- example:goml
create module shop;
create entity Order { id: Int @primary; total: Decimal; status: String };
-->
```goml
create view shop.LargeOrder {
  from o in Order
  where o.total >= 1000
  select { o.id; o.total }
}

alter view shop.LargeOrder {
  from o in Order
  where o.total >= 500
  select { o.id; o.total }
}

drop view shop.LargeOrder
```

- Uma view não guarda linhas, então `drop view` não precisa de `--allow-destructive`. Uma view renomeada é um `drop view`
  e um `create view`.
- Um banco não deixa uma tabela mudar debaixo de uma view que a lê. Por isso, `apply` e `script` derrubam as views que
  estão no caminho e as criam de novo antes do próximo bloco `sql` ou instrução de dados, ou no fim do arquivo. O arquivo
  não as cita, e nada é derrubado com `CASCADE`. No SQLite, toda view sai antes de uma tabela mudar.
- No PostgreSQL, o dono dessa view, os privilégios e os comentários dela, inclusive os das colunas, são devolvidos. Um
  trigger, uma rule, um default de uma coluna ou outra opção da view interrompe a migration, e um trigger de uma view no
  SQLite também: nada se perde em silêncio.
- No fim de cada arquivo, toda view precisa ler o que existe. Quando um membro que uma view lê sai, altere a view no
  mesmo arquivo.
- Uma view precisa do PostgreSQL 15. O `apply` pergunta ao servidor antes da primeira migration pendente e recusa com
  `ORM690`, sem nada aplicado. Um script pergunta no começo de cada migration que cria uma view, então as anteriores
  ficam.
- Uma view que nenhuma migration criou é sua, e também uma declarada como `external view`. Quando ela lê o que precisa
  mudar, a migration para: derrube-a em um bloco `sql` antes, e crie-a de novo depois, no PostgreSQL com os
  grants dela, que o `DROP VIEW` leva junto.

### Views materializadas

Uma [view `@materialized`](queries.md#views-que-guardam-as-suas-linhas-materialized) tem a annotation e as `rules` dela
também no arquivo:

<!-- example:goml
create module shop;
create entity Order { id: Int @primary; total: Decimal; status: String };
-->
```goml
create @materialized view shop.StatusTotal {
  from o in Order
  group o by o.status into g
  select { g.status; total = sum(from o in g select o.total) }

  rules {
    primary(status)
    index(total desc)
  }
}

alter @materialized view shop.StatusTotal {
  from o in Order
  group o by o.status into g
  select { g.status; total = sum(from o in g select o.total) }

  rules {
    primary(status)
  }
}
```

- O PostgreSQL a cria com as linhas e depois os índices. Quando uma tabela que ela lê muda, ela é criada de novo, o que
  executa a query outra vez. O SQLite cria uma view comum.
- Um `alter view` que muda só as `rules` cria e derruba índices, e as linhas ficam.
- Um que acrescenta ou retira `@materialized` cria a view de novo.
- Um índice que nenhuma migration criou se perde junto com a view, então a migration para quando a view precisa ser
  criada de novo: escreva-o em `rules`, ou derrube-o em um bloco `sql` antes.
- O que vem depois dela no mesmo arquivo, como uma instrução de dados, um bloco `sql` ou o preenchimento de uma coluna,
  pode gravar o que ela lê, por isso o arquivo termina com um `REFRESH` dela. Uma view que uma migration mais antiga
  criou não é lida de novo: as linhas dela esperam o próximo `refresh` da aplicação.
- As chaves valem para as linhas que existem quando ela é criada: escreva antes dela o que corrige as linhas.
- Uma nova sobre outra view materializada mostra as linhas que a outra guarda, que podem ser mais antigas do que o que o
  arquivo gravou.
- O `apply` pergunta ao PostgreSQL se uma tabela por baixo dela tem row level security, e então a recusa (`ORM699`) antes
  de a view ser criada. Um script pergunta o mesmo. Os dois perguntam de novo no fim de cada arquivo, seja o que for que
  ele tenha, com um comando para todas as views materializadas que o schema teve em algum momento do arquivo: onde row
  level security passou a existir por baixo de uma, pelo arquivo ou à mão desde então, o arquivo inteiro é recusado.
  Derrube a view, ou remova `@materialized`, naquele arquivo. O `status` avisa de uma que ganhou isso fora das
  migrations, também quando a view difere do que elas criaram.
- Um arquivo `without transaction` também é perguntado antes do primeiro comando, e ali é recusado sem nada feito, mesmo
  quando ele próprio desligaria o row level security: isso deve ficar em uma migration antes dele. Para isso, um script
  precisa de uma ferramenta que pare no primeiro erro (`psql -v ON_ERROR_STOP=1`). Quando o próprio arquivo liga o row
  level security, a pergunta no fim dele o encontra: o que rodou fica, e o arquivo não é registrado. Derrube a view em uma
  migration antes dele, ou desligue o row level security de novo, e aplique mais uma vez. O arquivo então roda desde o
  primeiro comando, por isso, depois de uma recusa no fim, cada comando precisa suportar ser executado duas vezes.
- Uma view que um arquivo anterior deixou a cargo de outra coisa (`external view`) pertence a quem a tem agora, e não se
  pergunta sobre ela.

### Views externas

Uma migration declara uma [view externa](custom-types-and-database-features.md#views-externas) inteira, o que não executa
nada:

<!-- example:goml
create module sales;
create entity sales.Sale { id: Uuid @primary; shop: Uuid; amount: Decimal };
-->
```goml
external @table("shop_revenue") view sales.ShopRevenue {
  shop: Uuid
  amount: Decimal
}
```

- O `create` a escreve quando a view é nova ou mudou, e quando uma `external entity` ou uma `view` daquele nome vira uma.
  Uma view que as migrations criaram fica no banco, e elas deixam de gerenciá-la.
- Uma `entity` do projeto que vira uma tem uma tabela com linhas, ativa ou mantida, então o `create` escreve um `todo` que
  pede o `drop entity` dela. Ele faz o mesmo para uma que vira uma `view`: uma tabela e uma view não podem ter o mesmo
  nome.
- `drop view` de uma view externa a esquece, e não executa nada.
- Uma view externa que **vira uma `view`** é escrita como `adopt view`, com a query dela, e também uma `external entity`
  que nomeava uma view. Uma que tem um `@table` diferente do da view é esquecida com `drop entity`, e a view é criada.
  `@table("revenue")` e nenhum `@table` são o mesmo nome só no PostgreSQL: dê à view o `@table` da entidade onde o projeto
  também roda no SQLite. De duas que se referem uma à outra, uma é declarada primeiro sem as referências dela. O
  `adopt view` não cria nada:

<!-- example:goml
create module sales;
create entity sales.Sale { id: Uuid @primary; shop: Uuid; amount: Decimal };
external @table("shop_revenue") view sales.ShopRevenue { shop: Uuid; amount: Decimal };
-->
```goml
adopt @table("shop_revenue") view sales.ShopRevenue {
  from s in Sale
  where s.amount > 0
  select { s.shop; s.amount }
}
```

  Antes de a migration ser executada, o `apply` compara o que existe. Ele recusa (`ORM691`) quando a view está faltando,
  não tem uma coluna, não tem `security_invoker` no PostgreSQL, ou tem outra query, e mostra as duas queries. Um script
  não as compara, e diz isso. No PostgreSQL, uma query cujas tabelas e subqueries têm outros aliases, ou nenhum, e que é igual em todo o
  resto é a mesma query. Qualquer outra diferença conta: `count(*)` é um `bigint`, então é `count(g) as Long`, e não `count(g)`, que
  é um `integer`. Com outros aliases, uma view cuja tabela ganhou, perdeu ou renomeou uma coluna desde que a view
  foi criada ainda é uma diferença, então o `adopt view` a recusa com `ORM691`. O SQLite compara o texto como foi escrito.

`apply`, `status` e `baseline` procuram cada view externa: que ela exista, que seja uma view, e que tenha cada coluna
declarada com o tipo dela. Uma diferença é `ORM436`. O SQLite não dá tipo a uma coluna calculada, então só o nome dela é
procurado. Elas são procuradas [quando uma entidade externa é](#entidades-externas): antes de a primeira migration ser
executada, ou logo antes da que declara a view onde uma pendente anterior a ela tem um bloco `sql`.

Assim, uma view que só o SQL consegue escrever, como uma sobre uma função que retorna várias linhas, leva três arquivos. O
primeiro cria a tabela:

<!-- example:goml
create module booking;
-->
```goml
create entity booking.Booking { id: Int @primary; room: String; is_pending: Bool }
```

O segundo cria a função e a view, para cada banco que o projeto tem:

<!-- example:goml
create module booking;
create entity booking.Booking { id: Int @primary; room: String; is_pending: Bool };
-->
```goml
postgres::sql {
  CREATE FUNCTION booking.pending_all_fn() RETURNS TABLE (id int, room text)
    LANGUAGE sql STABLE
    AS $$ SELECT id, room FROM booking.booking WHERE is_pending $$;
  CREATE VIEW booking.pending_all WITH (security_invoker = true) AS SELECT * FROM booking.pending_all_fn();
}
sqlite::sql {
  CREATE VIEW "pending_all" AS SELECT id, room FROM "booking.booking" WHERE is_pending;
}
```

E o terceiro a declara, o que o `create` escreve quando o schema tem a `external view`:

<!-- example:goml
create module booking;
create entity booking.Booking { id: Int @primary; room: String; is_pending: Bool };
-->
```goml
external @table("pending_all") view booking.Pending { id: Int; room: String }
```

- `migration create --empty --name pending_view` escreve o segundo arquivo, para ser preenchido à mão. A declaração vai em um
  arquivo depois dele: SQL no mesmo arquivo não é esperado.
- Uma view que uma query de GoodbQL consegue expressar fica melhor como uma [`view`](queries.md#views): ela é criada de novo
  quando uma tabela que lê muda.
- O PostgreSQL não vê o que uma função lê, então nem o `ORM699` nem o aviso do `status` enxergam row level security debaixo
  de uma. Escreva essa função como `SECURITY INVOKER`, que é o padrão, para que as policies valham para quem pergunta, e não
  coloque nenhuma view `@materialized` sobre ela.
- O `status` olha o banco como ele está, então antes de o segundo arquivo ser executado ele diz `ORM436`.

No PostgreSQL, o `status` também **avisa** quando uma view externa lê uma tabela com row level security, direta ou
indiretamente por outras views, e a view que lê a tabela não tem `security_invoker`, ou uma no caminho é materializada:
ela então mostra linhas que a policy esconde de quem pergunta. A mensagem cita a view, e o que o dono dela pode fazer.

### Uma view que não é o que as migrations criaram

Uma view das migrations aplicadas que não existe, é uma tabela ou, no PostgreSQL, não tem uma coluna ou o
`security_invoker` é `Diverged` (`ORM691`), com o que a corrige. O `baseline` recusa quando uma não existe, e anota o
resto. Uma view com outra query é um aviso do `status` e do `baseline`; das views que já
foram aplicadas, o `apply` compara as queries só no SQLite, e a de [uma que uma migration adota](#views-externas) nos dois
bancos. Pede-se ao PostgreSQL que escreva as duas queries, a partir de uma view temporária em uma transação que sofre rollback; onde a role
não pode criar nenhuma, o aviso diz que elas não foram comparadas. Lá, duas queries que diferem só nos aliases são a mesma.

O `baseline` registra mesmo assim uma view com outra query, e o `status --strict` termina com 1 até que as duas concordem:

- Onde os arquivos estão certos, execute o que a mensagem diz:
  - **O PostgreSQL substitui uma view** cujas colunas são as primeiras da outra, com os mesmos nomes e tipos na mesma ordem. A
    mensagem traz então o `CREATE OR REPLACE VIEW` a executar, que mantém o dono, os grants, os comentários e as views que a
    leem. Ele define de novo as opções da view: o `security_invoker` está na instrução, e a mensagem cita qualquer outra que a
    view tenha.
  - **Qualquer outra view é removida e criada de novo**, pelo `CREATE VIEW` que o `goodb migration script` escreve para ela.
    Uma materializada também, pois não tem `OR REPLACE`, com os índices dela. No PostgreSQL o `DROP VIEW` leva junto o dono, os
    **grants** e os comentários: anote-os antes, e conceda-os de novo. As views que a leem saem antes dela e são criadas depois,
    e perdem os delas também.
  - De uma view em que falta uma coluna, a mensagem traz as duas formas onde os tipos não foram comparados: no `apply`, e por
    uma role que não pode criar uma view temporária. Execute a primeira: o PostgreSQL a recusa, e não muda nada, onde as colunas
    são outras.
- Onde o banco está certo, escreva a query dele na `view` do schema, e execute `goodb migration create`: ele escreve um
  `alter view`, e o `apply` cria a view de novo a partir dele.

## Referências por chave e partes compartilhadas

Uma migration escreve uma referência por chave e as partes compartilhadas dela como o schema escreve,
`student: Student by (tenant_id shared, id)` ou `room: Room by (tenant_id shared, code)`. Uma renomeação do membro do
dono ou do alvo leva junto a chave estrangeira, e `keep` e `restore` deixam as colunas compartilhadas onde estão, já que
elas pertencem aos próprios membros. Uma referência toda compartilhada (que não tem coluna própria) é acrescentada com
`add`, alterada com `alter` (por exemplo, mudando `@when_deleted`), e removida com `drop` (já que não há coluna própria
para o `keep`).

Um membro que uma referência compartilha não sai antes da referência. Antes de `keep entity` do dono, escreva o `drop` da
referência primeiro; o `keep` da referência precisa vir antes do `drop` do membro. Caso contrário, é `ORM351`.

- Quando as colunas próprias da referência continuam as mesmas (por exemplo, ao acrescentar ou remover `tenant_id shared`
  ao lado de uma chave primária simples `id` com `unique(tenant_id, id)`), `alter` substitui a chave estrangeira
  diretamente. Começar a compartilhar é recusado (`ORM244`) sobre linhas que apontam para outro tenant.
- Quando mudar a chave acrescenta, remove ou substitui colunas próprias da referência, o `create` escreve um bloco
  `declare` para você completar.

### Um membro que vira relação

Um membro que guarda o código de uma sala vira uma relação com a sala sobre a mesma coluna. `rename` e `alter` de um mesmo
bloco são uma só mudança:

<!-- example:goml
create module app;

create entity Room {
  id: Int @primary;
  tenant_id: Int;
  code: String;
  rules { unique(tenant_id, code) }
}

create entity Booking {
  id: Int @primary;
  tenant_id: Int;
  room_code: String;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Booking {
  rename room_code to room
  // Rows that exist may not satisfy this; apply fails then (ORM244).
  alter room: Room by (tenant_id shared, code)
}
```

- A coluna é `room_code` antes e depois, então só a chave estrangeira é criada. Quando o nome é outro, a coluna é renomeada e os
  dados ficam: só `alter room: Room by (tenant_id shared, code)`, sobre `room: String`, faz de `room` a coluna `room_code`.
- A volta é `rename room to room_code` e `alter room_code: String`: a chave estrangeira sai e a coluna fica.
- Uma linha que não se refere a nada interrompe a migration, e nada dela fica. No SQLite a tabela é refeita, então o `script`
  recusa a mudança ali (`ORM243`): use o `apply`.
- Um índice, um `unique`, um `check`, uma chave primária de vários membros e um `by (…)` de outra entidade que citam o membro
  continuam citando a coluna dele, que passa a ser `room.code`. Escreva-os assim no schema. Uma view que lê o membro é
  alterada no mesmo arquivo.
- Crie a entidade a que a relação se refere antes do `alter`. Quando ela vem depois no arquivo, o que cita o membro cita
  todas as colunas da relação, também as compartilhadas. O mesmo vale dentro de um `declare`.
- Uma referência que foi mantida antes de o membro pelo qual ela se refere virar relação é restaurada em um `declare`.
- O `create` escreve a mudança quando tem certeza: o membro tem o mesmo nome, ou a mesma coluna, e a parte tem o mesmo tipo
  e tamanho. Senão, escreve o que escreve para dois membros quaisquer.

A relação tem uma só coluna própria, cujo tipo o `alter` pode dar ao membro; qualquer outra coisa é `ORM236`. Também é
`ORM236` um membro que é a chave primária inteira, que outra relação compartilha, ou que uma policy ou um índice com
chamada lê. Deixe esses membros como estão e adicione uma relação que os compartilha:
`add room: Room by (tenant_id shared, code shared with room_code)`.

## Coleções com tabela própria

Uma migration escreve [uma coleção assim](references-and-collections.md#coleções-com-tabela-própria) como o schema
escreve, com o `record` dos itens escrito onde ela está:

<!-- example:goml
create module app;

create entity Customer {
  id: Long @primary;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Customer {
  add addresses: List<record { street: String; zip: String? }>(table: "customer_addresses")
}
```

- O `create` escreve `add` para uma nova e `alter` para uma cujas opções ou cujo `record` mudaram; as linhas ficam. Uma
  coluna que `owner`, `key`, `index` ou `value` nomeia de novo é renomeada, e também uma nomeada a partir de um dono
  renomeado.
- **O que destrói linhas fica por sua conta.** Para uma coleção ou um membro de um `record` que saiu do schema, o
  `create` escreve um `todo` com o que escrever. `drop titles` derruba a tabela, e o `apply` só o executa com
  `--allow-destructive`. Não existe `keep` para uma coleção. Uma cuja tabela uma entidade assume [mantém as linhas](#uma-coleção-que-vira-uma-entidade).
- Uma mudança que as linhas não conseguem acompanhar (outro tipo de coleção, um tipo mais estreito, de valores para
  `record`, um membro obrigatório de um `record`) também é um `todo`: escreva-a com `declare`, ou mova as linhas com
  `sql`.
- **Um membro renomeado de um `record`** é um que sai e um que é novo. Mantenha a coluna dele com `@column`: quando nada
  mais mudou, o `create` deixa um `todo` com o `declare` que mantém os valores. Um `@check` que cita o membro conta como
  uma mudança, e o `todo` então diz sobre o que o `declare` precisa ser. Para renomear também a coluna, o `run` do
  `declare` a renomeia e, no PostgreSQL, cada constraint nomeada a partir dela (`ALTER TABLE … RENAME CONSTRAINT`).
- Transformar uma coluna em uma tabela, ou o contrário, move dados: o `create` não escreve nada (`ORM418`). Escreva uma
  migration com `create --empty`: acrescente o membro com outro nome, copie os valores com `sql`, remova o antigo e
  renomeie o novo.
- `keep entity` do dono deixa as tabelas dele onde estão, e `drop entity` as derruba junto com ele.

### Uma coleção que vira uma entidade

Um item não tem policy própria: chega-se a ele onde se chega à linha do dono. Quando os itens precisam de uma, ou de uma referência,
a coleção vira uma entidade **sobre a mesma tabela**, e as linhas ficam onde estão. Antes:

```goql
module app

session tenant_id: Uuid

record Address { street: String; zip: String? }

entity Customer {
  tenant_id: Uuid @default(session.tenant_id)
  id: Int
  addresses: List<Address>(table: "customer_addresses")

  rules {
    primary(tenant_id, id)
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

Depois, onde uma role própria lê os endereços de todos os tenants:

```goql
module app

session tenant_id: Uuid

entity Customer {
  tenant_id: Uuid @default(session.tenant_id)
  id: Int
  addresses: Set<Address>

  rules {
    primary(tenant_id, id)
    postgres::policy(tenant_id == session.tenant_id)
  }
}

@table("customer_addresses")
entity Address {
  tenant_id: Uuid @column("customer_tenant_id") @default(session.tenant_id)
  customer: Customer by (tenant_id shared, id) @when_deleted(delete)
  position: Int
  street: String
  zip: String?

  rules {
    primary(tenant_id, customer, position)
    postgres::policy(tenant_id == session.tenant_id)
    postgres::policy(true, to: "courier", for: "select")
  }
}
```

O `create` deixa um `todo` para cada lado, pois não tem como saber que as linhas são as mesmas. Escreva um `declare` no lugar dos dois,
que não executa nada, e depois dele o que o banco ainda não tem:

<!-- example:goml
create module app;

create session tenant_id: Uuid;

create entity Customer {
  tenant_id: Uuid @default(session.tenant_id);
  id: Int;
  addresses: List<record { street: String; zip: String? }>(table: "customer_addresses");

  rules {
    primary(tenant_id, id);
    postgres::policy(tenant_id == session.tenant_id);
  }
}
-->
```goml
module app

declare {
  alter entity Customer { drop addresses }

  create @table("customer_addresses") entity Address {
    tenant_id: Uuid @column("customer_tenant_id")
    customer: Customer by (tenant_id shared, id) @when_deleted(delete)
    position: Int
    street: String
    zip: String?

    rules {
      primary(tenant_id, customer, position)
    }
  }
} run {}

postgres::sql { DROP POLICY customer_addresses_policy ON app.customer_addresses; }

alter entity Address {
  alter tenant_id: Uuid @column("customer_tenant_id") @default(session.tenant_id)
  add postgres::policy(tenant_id == session.tenant_id)
  add postgres::policy(true, to: "courier", for: "select")
}
```

- **A entidade no `declare` diz o que a tabela tem**: as colunas da chave do dono (`<owner>_id`, ou
  `<owner>_<part>` para cada parte, a menos que `owner:` dê o nome), `position`, `key` ou `value` e os membros do `record`, cada um
  sob a sua coluna; a chave primária do dono e depois a posição, a chave ou o valor; e `@when_deleted(delete)`, pois os itens vão com
  o dono. O Goodb não a compara com a tabela ao aplicar: rode o `status` depois, que cita uma constraint que difere.
- **Policies e defaults de sessão não são para um `declare`** (`ORM243`). Eles vão no `alter entity` depois dele.
- **A tabela de uma coleção tem a policy do dono**, onde o dono tem uma. Descarte-a em um `postgres::sql`, antes que
  o `alter` crie a da entidade, que tem o mesmo nome. Um dono sem policy não tem nenhuma: deixe essa linha de fora.
- **A entidade precisa de uma policy própria para toda role**, como a primeira acima. Se ela não deve ter nenhuma, escreva
  `ALTER TABLE app.customer_addresses DISABLE ROW LEVEL SECURITY;` ao lado do `DROP POLICY`. O row level security continua ligado
  depois que a policy sai, e então nenhuma role além da dona da tabela lê qualquer linha, sem erro. O `status` e o `baseline` avisam de
  uma tabela assim, e o `apply` depois de rodar. Sem o row level security, toda role com um grant lê todas as linhas dela.
- O `apply` pede `--allow-destructive`, pois o arquivo diz `drop addresses`. Nada é descartado: o `run` está vazio. Leia o que
  mais está pendente antes de passá-la.
- É uma única migration, em uma única transação, então nenhuma outra conexão vê a tabela sem uma policy. O SQLite roda o mesmo arquivo,
  sem as policies.
- Um shape que lia `addresses` na ordem das posições agora lê um `Set`: escreva `order by` onde a ordem importa.

**Onde o tenant é uma referência**, como `shop: Shop` no lugar de `tenant_id: Uuid`, a entidade tem uma foreign key que a tabela
não tem: a tabela de uma coleção se refere só ao dono. O membro é `shop: Shop @column("order_shop_id")`, e o `run` do `declare`
cria a chave:

<!-- example:goml
create module app;

create entity Shop { id: Int @primary };

create entity Order {
  shop: Shop;
  id: Int;
  lines: List<String>(table: "order_line");

  rules { primary(shop, id) }
}
-->
```goml
module app

declare {
  alter entity Order { drop lines }

  create @table("order_line") entity Line {
    shop: Shop @column("order_shop_id")
    order: Order by (shop shared, id) @when_deleted(delete)
    position: Int
    value: String

    rules { primary(shop, order, position) }
  }
} run {
  postgres::sql {
    ALTER TABLE app.order_line ADD CONSTRAINT order_line_order_shop_id_fkey
      FOREIGN KEY (order_shop_id) REFERENCES app.shop (id);
  }

  sqlite::sql {
    CREATE TABLE "order_line_new" (
      "order_shop_id" INTEGER NOT NULL,
      "order_id" INTEGER NOT NULL,
      "position" INTEGER NOT NULL,
      "value" TEXT NOT NULL,
      PRIMARY KEY ("order_shop_id", "order_id", "position"),
      FOREIGN KEY ("order_shop_id") REFERENCES "app.shop" ("id"),
      FOREIGN KEY ("order_shop_id", "order_id") REFERENCES "app.order" ("shop_id", "id") ON DELETE CASCADE
    );
    INSERT INTO "order_line_new" SELECT "order_shop_id", "order_id", "position", "value" FROM "order_line";
    DROP TABLE "order_line";
    ALTER TABLE "order_line_new" RENAME TO "order_line";
  }
}
```

- O `todo` que o `create` deixa cita as foreign keys que faltam na tabela, com o SQL do PostgreSQL. Com um `run` vazio, o `apply` avisa
  sobre cada uma e o `status` é `Diverged` (`ORM645`).
- O SQLite não acrescenta uma foreign key a uma tabela, então lá a tabela é escrita de novo. Deixe de fora o bloco de um banco que o projeto não
  tem. Onde ele tem os dois, os dois são necessários: um `declare` sem nada a executar em um deles é recusado nele.

## Blocos SQL

Uma migration guarda SQL onde o `create` não consegue escrever uma mudança, ou onde só o banco sabe dizê-la:

```goml
sql { DELETE FROM app.audit WHERE id < 0; }
postgres::sql { CREATE INDEX audit_at ON app.audit (at); }
sqlite::sql { CREATE INDEX "audit_at" ON "app.audit" (at); }
```

`sql { … }` roda em todos os bancos, `postgres::sql { … }` só no PostgreSQL e `sqlite::sql { … }` só no SQLite:
`database::thing` existe só naquele banco, e é escrito com `::`. Não há forma para uma lista de bancos: escreva um bloco
para cada um. Nem `postgres` nem `sqlite` é uma palavra reservada.

Versões anteriores escreviam `sql(postgres) { … }` e `sql(sqlite) { … }`. Cada um agora é `ORM105` com o texto novo, e o
conversor os reescreve, deixando cada corpo byte por byte:

```bash
dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
```

O hash de uma migration é o do texto dela, então execute `goodb migration lock` depois disso.

## Checks escritos em SQL

Um [check escrito em SQL](types-and-constraints.md#checks-escritos-em-sql) está em uma migration como está no schema. Uma
mudança do texto, do banco ou do nome dele é um `remove` e um `add`. `remove postgres::check(name: "x")` remove o do
PostgreSQL, e `remove check(name: "x")` todos os checks com aquele nome. Um SQL que o banco recusa interrompe a migration
que o acrescenta.

Renomear uma coluna não muda o texto de um check. O banco reescreve a constraint que ele tem, enquanto o schema e as
migrations mantêm o nome antigo. O `create` diz isso em um comentário onde escreve ou sugere uma renomeação. Altere o SQL
na mesma migration:

<!-- example:goml
create module app;

create entity Item {
  id: Long @primary;
  code: String;

  rules {
    check("length(code) = 3", language: "sql", name: "code_length");
  }
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Item {
  rename code to sku
  remove check(name: "code_length")
  add check("length(sku) = 3", language: "sql", name: "code_length")
}
```

O mesmo vale para uma coluna removida: remova naquela migration o check que a cita.
Uma mudança do tipo de uma coluna que o SQL cita escreve o check de novo com o texto que as migrations guardam, então
atualize o SQL antes dessa mudança, ou junto com ela.

O PostgreSQL segue sem essa alteração. O SQLite também, até que uma migration precise construir a tabela de novo, o que
ele então recusa: a tabela tem uma constraint que nenhuma migration declara. Uma migration que só muda o SQL, antes
daquela, deixa-a rodar. Um banco novo, ou um check acrescentado de novo mais tarde, recebe o texto antigo e falha nele.

**Um check que passa de SQL para a linguagem**, com a mesma regra e o mesmo nome, não precisa de nada do banco. O `create`
escreve o `remove` e o `add`, que fazem a constraint de novo e leem todas as linhas. Coloque os dois em um `declare` com um
`run` vazio, e as migrations conhecem a forma nova enquanto nada é executado:

<!-- example:goml
create module app;

create entity Booking {
  id: Long @primary;
  starts_on: Date;
  ends_on: Date;

  rules {
    check("starts_on <= ends_on", language: "sql", name: "booking_dates");
  }
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
declare {
  alter entity Booking {
    remove check(name: "booking_dates")
    add check(starts_on <= ends_on, name: "booking_dates")
  }
} run {}
```

- O Goodb não compara as duas regras: saber que são a mesma cabe a você. Onde elas diferem, deixe o que o `create` escreveu.
- O SQLite compara o texto da constraint quando uma migration posterior constrói a tabela de novo. Maiúsculas, espaços e aspas em
  nomes não contam, mas `ends_on >= starts_on` é um texto diferente de `starts_on <= ends_on`, e essa migration é então recusada.
  Mantenha o que o `create` escreveu para um check assim.
- Um check que um [bloco `sql`](#blocos-sql) criou não está em nenhuma migration, então não tem `remove`: o `declare` só o acrescenta.

## Instruções de dados

Uma migration grava linhas com o `insert`, o `update` e o `delete` de uma
[mutation](mutations.md), com literais e `now()`; `set` aceita `+=`, `-=` e
[`??=`](mutations.md#atribuindo-só-o-que-está-faltando):

<!-- example:goml
create module app;

create entity Plan {
  id: Int @primary;
  name: String;
}

create entity Customer {
  id: Int @primary;
  plan: Int?;
}

create entity Coupon {
  id: Int @primary;
  code: String;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
insert Plan p { p.id = 1; p.name = "free" }
update Customer c where c.plan is null set { c.plan = 1 }
delete Coupon c where c.code == "expired"
```

Uma instrução é lida contra o schema **como ele está na linha dela**, então continua certa quando uma migration posterior
renomeia ou remove o que ela cita; um nome que uma linha anterior removeu é `ORM239`. Ela não aceita parâmetros, `with`,
`returning`, `when` nem chamada de uma função do banco, e `insert` grava uma linha. Para gravar uma referência para um com
um literal, atribua as partes da própria chave dela (`t.boss.id = 1`, ou `t.boss = null` para uma referência opcional);
para comparar uma com um literal, cite a parte da chave (`t.boss.id == 1`).

Um `insert` que omite um membro cujo `@default` chama uma função a chama, como o de uma mutation: a função como as
migrations a declaram naquela linha. Uma função sem nome para um banco, como uma só de `postgres::` no SQLite, deixa a
migration sem SQL ali: o `apply` não executa nenhuma migration pendente e o `script` não grava nada, então atribua o
membro. Uma migration não tem sessão: um `session.x` escrito em uma instrução é `ORM239`, e um membro cujo `@default` é
`session.x` precisa ser atribuído.

O `apply` executa as instruções na transação da migration delas, na ordem escrita, e diz quantas linhas cada uma afetou
(sem contar as de um cascade ou de um trigger). Uma migration `without transaction` não tem nenhuma. Quando o banco recusa
uma (`ORM251`), nada da migration é mantido. O SQLite confere as referências das linhas antes do commit, onde o PostgreSQL
as confere em cada instrução, exceto para uma referência com
[`@checked_at(commit)`](references-and-collections.md#chaves-estrangeiras). O `script` grava as mesmas instruções com os
valores dentro delas; para o SQLite, uma que muda uma coleção precisa das funções do provider do Goodb, que o shell
`sqlite3` não tem.

O PostgreSQL não altera uma tabela que ainda tem linhas a conferir. Por isso, em um schema com `@checked_at(commit)`,
qualquer mudança do schema que venha depois de uma instrução de dados ou de um bloco `sql`, inclusive uma entidade nova,
faz as linhas serem conferidas antes (`SET CONSTRAINTS ALL IMMEDIATE`): grave as linhas que precisam umas das outras sem
uma mudança assim entre elas. Uma instrução de dados sobre uma tabela com uma [policy forçada](multi-tenancy.md) também
faz a conferência, das próprias linhas e das que estão esperando. O Goodb não sabe o que um bloco `sql` faz: comece um
que altera uma tabela depois de linhas terem sido gravadas com `SET CONSTRAINTS ALL IMMEDIATE;`, ou o PostgreSQL o recusa
(`pending trigger events`). As linhas que as instruções de dados gravam depois do bloco voltam a esperar o commit.

## Aplicando

O `apply` obtém um lock do banco durante toda a execução, para que processos que começam juntos se revezem, e executa cada
migration em uma transação. No SQLite, o lock é um arquivo ao lado do banco, `<database>.goodb-lock`, que continua lá
depois da execução: deixe-o fora do controle de versão. O `apply` para na primeira que falha. Ele imprime o que aplicou e
depois a falha: o arquivo, a linha, o SQL, o que o banco disse e o que tinha sido aplicado antes (`ORM244` quando linhas
recusam, com a query que as encontra; `ORM251` nos outros casos).

Uma migration com `drop` é recusada sem `--allow-destructive` (`ORM245`). O histórico é `"goodb"."migration_history"` no
PostgreSQL e `goodb_migration_history` no SQLite. Ele é registrado por nome, então uma migration que foi renumerada por um
rebase não é executada de novo.

O SQLite altera a tabela no lugar onde o `ALTER TABLE` consegue, e a reconstrói nos outros casos, mantendo as linhas. Ele
recusa uma reconstrução que perderia uma coluna, uma view ou um trigger que os arquivos não conhecem (`ORM249`).

## Extensões

O `create` escreve as [extensões](custom-types-and-database-features.md#extensões-do-postgresql) do schema antes dos
módulos e das tabelas, na ordem das declarações delas:

```goml
create postgres::extension unaccent @schema("public")
```

| Comando | O que faz |
| --- | --- |
| `create postgres::extension x @schema("s")` | Ativa a extensão, criando o schema quando ele está faltando |
| `alter postgres::extension x @schema("s")` | Move a extensão (`ALTER EXTENSION … SET SCHEMA`) |
| `keep postgres::extension x` | Registra que ela saiu do schema; o banco a mantém |
| `restore postgres::extension x` | Traz de volta uma mantida |
| `drop postgres::extension x` | Remove a extensão; o `apply` precisa de `--allow-destructive` |

Uma extensão que sai do schema não é derrubada: o `create` escreve `keep`, com o `drop` como comentário ao lado, e o
`status` a lista como mantida. O SQLite ignora todas elas.

Antes de executar a primeira migration pendente, o `apply` olha cada extensão que elas citam:

| Encontrado | Então |
| --- | --- |
| Não ativa, pode ser criada | Cria a extensão na transação da migration dela |
| Ativa no schema declarado | Nada a fazer, mesmo para uma role sem o direito de criar extensões |
| Ativa em outro schema | Recusa (`ORM252`): escreva `@schema`, ou mova-a com `ALTER EXTENSION … SET SCHEMA` |
| Sem direito de criá-la | Recusa (`ORM253`) antes de mudar qualquer coisa, com o comando para um administrador |
| Não está no servidor, ou exige uma que não está ativa | Recusa (`ORM254`): instale-a no servidor, ou declare o que ela exige |

O dono de uma extensão trusted não consegue movê-la: isso também é `ORM253`. Um servidor com regras próprias pode recusar
o que o catálogo permite; o `apply` então diz o erro do banco com o mesmo código, e a migration sofre rollback. Um
`script` leva as mesmas proteções, e para em uma extensão que está ativa em outro lugar.

## Índices

Uma migration diz um [índice](types-and-constraints.md#índices) com as palavras do schema:

<!-- example:goml
create module app;
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
create entity Ticket {
  id: Long @primary
  status: String
  tenant_id: Long
  created_at: DateTime

  rules {
    index(status, where: status == "open", name: "ix_ticket_open")
  }
}
```

<!-- example:goml
create module app;

create entity Ticket {
  id: Long @primary;
  status: String;
  tenant_id: Long;
  created_at: DateTime;

  rules {
    index(status, where: status == "open", name: "ix_ticket_open");
  }
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Ticket {
  add index(tenant_id, created_at desc)
  remove index(name: "ix_ticket_open")
}
```

- `create entity … { … rules { index(…) } }` e `add index(…)` trazem um índice, e `remove index(name: "…")` retira o
  índice daquele nome, que é o nome que o PostgreSQL tem, escrito ou derivado; um índice unique parcial também. Um membro
  repetido por `alter` ou `restore` não diz nenhum índice.
- O `migration create` escreve o que difere. Um índice alterado é removido e acrescentado.
- Um índice derrubado não perde dados, então não pede `drop` nem `--allow-destructive`.
- Um índice unique parcial acrescentado sobre linhas que se repetem faz o `apply` falhar (`ORM244`), e o `create` avisa
  disso.
- Um membro ou uma entidade renomeada mantém os índices, e um nome derivado acompanha. Um membro que é removido ou mantido
  leva junto os índices que o citam, nos membros ou na condição.
- Um índice sobre uma parte de uma referência (`index(room.id, day)`) acompanha a renomeação da referência e da parte.
  Onde a parte sai da chave da referência, o `create` escreve o `remove index(name: "…")` dele. O mesmo vale para uma
  parte no `where:` de um índice e em um `check`.
- Uma reconstrução de uma tabela do SQLite cria os índices de novo. Ela é recusada (`ORM249`) enquanto a condição SQL de um
  índice cita uma coluna que foi renomeada ou removida, como para um [check em SQL](#checks-escritos-em-sql): remova o
  índice, ou acrescente-o com o SQL novo.
- O `status` responde `Diverged` (`ORM574`), e sai com 1, para um índice das migrations aplicadas que o banco não tem ou
  tem como outro. O `apply`, depois de executar, e o `baseline`, para o que registra, avisam do mesmo; o `mark` não olha
  nada. Veja [o que é comparado](#o-que-é-comparado-em-um-índice).
- `CREATE INDEX CONCURRENTLY` não é oferecido, porque uma migration roda em uma transação: construir um índice bloqueia as
  escritas da tabela dele pelo tempo que levar.

### Índices sobre membros calculados

Um índice sobre um [membro calculado](types-and-constraints.md#um-índice-sobre-um-membro-calculado) está em uma migration como a expressão
que o membro tinha, entre parênteses, e não como o nome dele, já que um arquivo é reproduzido depois que o corpo mudou. O `name:` dele é
sempre escrito:

<!-- example:goml
create module app;

create entity Sale {
  id: Int @primary;
  total: Decimal;
  discount: Decimal?;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Sale {
  add index((total - (discount ?? 0)) desc, id, name: "sale_net_id_idx")
}
```

- **Quando o corpo muda, `create` escreve a remoção e o novo índice** de cada índice que o lê, diretamente ou por outro membro, em qualquer
  módulo. Uma mudança que deixa o SQL como estava, como um parêntese que nada significa ou um `let`, não escreve nada.
- Um `unique` que é criado de novo faz o `apply` falhar onde as linhas se repetem (`ORM244`), como qualquer outro.
- A expressão lê as colunas da tabela, literais e as funções que as migrations declaram. Ela acompanha a renomeação de um membro, e um
  membro que é removido leva o índice com ele.
- `status` e `adopt` comparam a expressão como fazem com [uma chamada na chave](#o-que-é-comparado-em-um-índice).

### Membros calculados que a tabela guarda

Um membro calculado com [`@stored`](types-and-constraints.md#um-membro-calculado-que-a-tabela-guarda) está em uma migration como um
membro, com o tipo dele e com a expressão que ele tinha, que lê os membros da linha pelos nomes:

<!-- example:goml
create module app;

create entity Payment {
  id: Int @primary;
  created_at: DateTime;
  paid_at: DateTime?;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Payment {
  // The database computes it for each row: the table is written again, and is locked meanwhile.
  add moment: DateTime @stored(paid_at ?? created_at)
}
```

- **`add` e outro corpo escrevem a tabela inteira de novo**, e ninguém a lê nem a escreve enquanto isso. O `create` diz isso acima do
  comando. Para uma tabela grande, escolha a hora.
- Quando o corpo muda, o `create` escreve `alter moment: DateTime @stored(…)`. Nenhum banco muda aquilo de que uma coluna é calculada,
  então a coluna e os índices sobre ela são criados de novo. Nada se perde: os valores vêm da linha.
- `@stored` posto em um membro é um `add`, e tirado é um `drop`, que não é destrutivo. Um índice sobre o membro é removido e adicionado junto,
  já que ele está sobre uma expressão sem `@stored` e sobre uma coluna com ele.
- Ele acompanha a renomeação de um membro que lê. `drop` e `keep` de um membro desses são recusados enquanto a coluna o lê: o `create`
  escreve antes o que a coluna passa a ser. Uma mudança do tipo de um membro desses cria a coluna de novo em volta dela.
- Ele não aceita `= valor`, e as linhas que existem têm o delas na hora. O SQLite não adiciona uma coluna dessas a uma tabela que existe,
  então lá a tabela é criada de novo, o que um script não consegue fazer.
- Um membro com valores que alguém escreveu só vira um calculado pela sua mão: o `create` escreve um `todo` com o `drop`, que é
  destrutivo, e o `add`.
- `status` e `baseline` perguntam ao banco o que ele calcula, e comparam isso como fazem com a expressão de
  [um índice](#o-que-é-comparado-em-um-índice). Uma coluna de outra expressão é `ORM665`, com a coluna como ela deve ser.

`adopt moment: DateTime @stored(…)` em `alter entity` assume uma coluna que o banco já calcula: o `apply` compara o tipo e a expressão
dela antes de qualquer coisa rodar, e então só a registra. Uma coluna que não é guardada (`VIRTUAL`), que alguém escreve, ou que é
calculada de outro jeito é `ORM575`. Vale o que é dito de [adotar um índice](#adotando-um-índice): as migrations antes dela deixam a
coluna como está, e o arquivo é travado de novo depois da edição.

### Adotando um índice

O `create` não olha nenhum banco, então para um índice que o banco já tem ele escreve `add index(…)` (ou
`rules { index(…) }` em `create entity`), que falha com `42P07`, ou com `already exists` no SQLite. Troque a palavra:

<!-- example:goml
create module app;

create entity Ticket {
  id: Long @primary;
  tenant_id: Long;
  created_at: DateTime;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Ticket {
  adopt index(tenant_id, created_at desc)
}
```

O `adopt` aceita o que o `add` aceita: `index`, `postgres::index` e `unique(…, where: …)`. O `apply` procura o índice pelo
nome antes de qualquer coisa daquela migration ser executada, e [o compara](#o-que-é-comparado-em-um-índice); ele não
executa SQL e registra. Um que está faltando ou é outro, inclusive pela condição, é `ORM575`, que diz o que difere. Para o
replay, é um `add`. Quando a condição significa o mesmo e está escrita de um jeito que não é aceito como igual, crie o
índice de novo como a migration diz, ou diga-o no schema e no `adopt` como SQL (`where: "…", language: "sql"`).
O arquivo já não é o que o `create` transformou em hash: execute `goodb migration lock`, ou o `status --strict` falha por
causa do hash desatualizado (`ORM235`).

O banco é comparado como as migrations anteriores o deixaram, então a migration de um `adopt` deixa como estava aquilo
sobre o que o índice está: uma que cria, derruba, renomeia ou move a tabela dele, renomeia, remove ou cria de novo uma
coluna da chave, do `include:` ou da condição dele, ou remove um índice daquele nome da tabela é recusada. Renomeie em uma
migration posterior. Um índice que o banco tem com outro nome não é encontrado: escreva o `name:` dele. Para um
`create entity`, a tabela é nova e não tem índice para adotar. O `script` não grava nem confere nada para um `adopt`, e
diz que a condição de um índice adotado, e as chamadas e collations da chave dele, não são comparadas. `adopt` não faz
parte de `declare`.

### O que é comparado em um índice

O índice é procurado pelo nome, e o que o catálogo do banco diz sobre ele é comparado: a tabela, as colunas em ordem, com
a direção e o lugar do NULL, se é unique, o método de acesso e o `include:` (PostgreSQL), `NULLS NOT DISTINCT` (que
[`distinct_nulls: false`](types-and-constraints.md#nulos-que-são-iguais) diz), se é válido, e se tem uma condição.
O índice de uma constraint `DEFERRABLE` é outro, não importa o que o `INITIALLY` dela diga: o `on conflict` não o aceita,
e ele pode guardar duas linhas iguais até o commit.

Quando um índice parcial coincide na estrutura, a condição `where` dele também é comparada, pelo `status`, pelo `baseline`
e, para um índice adotado, pelo `apply`. No PostgreSQL, o Goodb compara o `pg_get_expr` do índice existente com o do
declarado, construído sobre uma cópia temporária da tabela dentro de uma transação que sofre rollback, sem deixar nada no
banco. Assim, o que o PostgreSQL escreve de um mesmo jeito é uma mesma condição, como `IN` e `= ANY`, ou os casts que ele
acrescenta. No SQLite, ele compara os tokens do `WHERE` de `sqlite_schema`, ignorando espaços, comentários, aspas,
maiúsculas e minúsculas de palavras-chave e identificadores, os parênteses externos e `!=` no lugar de `<>`. Nada além
disso é aceito como igual: condições que apenas significam o mesmo, como os dois lados de um `AND` trocados, ou `==` no
lugar de `=` no SQLite, diferem. Difere também, no SQLite, um parêntese a mais ou a menos dentro da condição.

O que uma diferença faz depende de quem pergunta:

- O `apply`, para um [índice adotado](#adotando-um-índice), recusa a migration (`ORM575`) antes de qualquer coisa dela ser
  executada, com a condição do banco e a da migration.
- `status` e `baseline` **avisam**, com as duas condições (o `status` mantém `State: UpToDate` e o código de saída `0` sem
  `--strict`).

Uma condição que não pode ser comparada, como quando a role do PostgreSQL não consegue criar uma tabela temporária, ou
outra sessão mantém a tabela bloqueada por mais de um segundo, é um aviso com o motivo, e nunca uma recusa. Operator
classes não são comparadas.

Uma [chamada na chave](types-and-constraints.md#um-índice-sobre-uma-função) também é comparada. O PostgreSQL escreve a
chamada do índice declarado e a do que ele tem sobre a mesma cópia temporária da tabela; no SQLite, os tokens são
comparados. Uma chamada que difere faz dele outro índice, e não um aviso. Onde as duas não podem ser comparadas, como
quando a role não consegue criar uma tabela temporária, `status` e `baseline` avisam com o motivo, e o `adopt` recusa
(`ORM575`).

O mesmo vale para uma **collation**: um índice que ordena uma coluna por uma collation diferente da collation da coluna,
como `(name COLLATE "C")`, ou uma chamada por uma collation diferente da que ela tem por si, como
`lower(name COLLATE pg_c_utf8)`, é outro índice. A mensagem cita a collation. O GoodbQL não tem forma para isso, então um
índice assim fica em um [bloco `sql`](#blocos-sql), com um nome que nenhum índice declarado tem.

No PostgreSQL, `adopt unique(shop, code, distinct_nulls: false, name: "…")` aceita também o índice de uma constraint
`UNIQUE NULLS NOT DISTINCT`, e `remove index(name: "…")` remove essa constraint. No SQLite, a chave precisa ser a que o
Goodb cria: `(shop, ifnull(code, ''), code IS NULL)`.

A mensagem cita a tabela, o índice, o que difere e o comando que cria o índice das migrations.

### Períodos que não se sobrepõem

[`postgres::no_overlap`](types-and-constraints.md#períodos-que-não-se-sobrepõem) é acrescentado, adotado e removido como um
índice, e é uma constraint do PostgreSQL:

<!-- example:property GoodbDatabases=PostgreSql -->
<!-- example:goml
create module app;

create postgres::extension btree_gist;

create entity Booking {
  id: Long @primary;
  room: Int;
  starts: DateTime;
  ends: DateTime;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Booking {
  add check(starts < ends)
  add postgres::no_overlap(starts, ends, per: room)
}
```

- **Escreva o `add check` antes do `add postgres::no_overlap`**, como o `create` faz. Na outra ordem, uma linha que termina
  antes de começar falha com o `22000` do PostgreSQL, que não cita nem a tabela nem o check.
- `remove postgres::no_overlap(name: "…")` a retira. O check é acrescentado e removido por si, e no fim de um arquivo uma
  regra tem o seu check, como em um schema.
- **Linhas que já se sobrepõem** fazem o `apply` falhar (`ORM244`), com a query que lista os pares, e nada fica para trás. O
  `create` avisa disso. O PostgreSQL não aceita `NOT VALID` aqui.
- **O `add` bloqueia a tabela para leituras e escritas** enquanto cria o índice e verifica cada linha. Esse tempo cresce com
  as linhas da tabela: experimente antes em uma cópia de uma tabela grande. **400 000 linhas levaram cerca de 12 segundos** no
  PostgreSQL 17, e cerca de 10 no 18, enquanto um `unique` sobre duas colunas da mesma tabela levou um quarto de segundo. Era um
  servidor com um processador de 2,7 GHz e a tabela em memória, com 1000 salas de 400 reservas cada e um `Uuid` no `per:`.
- O PostgreSQL não tem `CONCURRENTLY` para ela, e 1 GB de `maintenance_work_mem` em vez de 64 MB deu o mesmo tempo. O que o
  encurta é um `where:` que deixa linhas de fora: na mesma tabela, uma regra sobre as últimas 40 000 linhas levou 1,1 segundo.
  Ela então vale só para essas linhas, por isso deixe de fora só o que ninguém mais grava, como reservas que já terminaram há
  muito tempo.
- Um membro, uma referência ou uma entidade que muda de nome mantém a regra, e um nome derivado acompanha. Antes que um
  membro dela seja removido ou mantido só no banco, o `create` escreve o `remove`.
- Outro tipo para o início e o fim exige um `declare`, como qualquer tipo, e o `create` escreve o `remove` da regra antes dele
  e o `add` depois.
- O `status` diz `ORM645`, e o `apply` e o `baseline` avisam, de uma regra que falta no banco ou que lá é outra, com o SQL que a
  cria. As partes dela são comparadas em qualquer ordem, com o `where:` dela e com o fato de não ser `DEFERRABLE`; os limites
  `'[)'` escritos por extenso são a mesma regra, e `'[]'` é a de `includes_end: true`. O que não pôde ser comparado é um aviso.
- `adopt postgres::no_overlap(…, name: "…")` assume uma que um bloco `sql` criou, e recusa outra, com as duas definições
  (`ORM575`): com outros limites, outro `where:`, `DEFERRABLE`, ou sobre uma coluna gerada de um range, que fica no seu bloco
  `sql`. Uma sobre `daterange(first_day, last_day, '[]')` é adotada
  [com `includes_end: true`](types-and-constraints.md#um-período-que-tem-o-seu-último-dia); uma sobre
  `daterange(first_day, last_day + 1)` é outro texto, e fica no seu bloco. A regra com a opção e sem ela são duas: o `create`
  escreve um `remove` e um `add`. Ele
  trata só da regra: onde o banco não tem um check assim, o `create` escreve ao lado dele o
  `add check(…)` do schema.

## Valores de sessão e policies

O `create` escreve os [valores de sessão e policies](multi-tenancy.md) do schema: um valor de sessão antes do que o lê, e
uma policy no bloco `rules` da entidade que ela protege.

<!-- example:goml
create module app;
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
create session tenant_id: Uuid

create entity Note {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

| Comando | O que faz |
| --- | --- |
| `create session x: T @setting("a.b")` | Declara o valor; sem `@setting`, a setting toma o nome do módulo e do valor |
| `alter session x: T @setting("a.b")` | Declara o valor de novo, inteiro; o que o lê é escrito de novo |
| `drop session x` | Remove o valor, quando nada mais o lê |
| `alter entity E { add postgres::policy(…) }` | Junta a condição à policy da tabela com `AND` |
| `alter entity E { remove postgres::policy(…) }` | Remove a condição, escrita como foi declarada; o `apply` precisa de `--allow-destructive` |

O `create` escreve sozinho só o que restringe — inclusive ganhar `force: true` em uma policy existente (`remove` + `add`).
Uma policy que sai do schema, muda ou perde `force: true` é um comentário no arquivo para você decidir, e aplicar a
remoção dela exige `--allow-destructive`. Nem ganhar nem perder `force: true` derruba ou recria a policy: o PostgreSQL
recebe só `ALTER TABLE … FORCE ROW LEVEL SECURITY` ou `NO FORCE ROW LEVEL SECURITY`. `status`, `apply` e `baseline` também
conferem `relforcerowsecurity` onde o schema declara `force: true`, relatando a falta dele como `ORM554` (e deixando
intocado, com um aviso, um `FORCE` não declarado, pelo qual o `status --strict` termina com 1: declare `force: true` onde
a tabela o mantém).

Qualquer migration do PostgreSQL que contenha uma instrução de dados `.goml`, um preenchimento de coluna
(`alter c: T = value` ou `alter c: T? = value`), uma coluna acrescentada com `@default(f())`, um check escrito em SQL
(`language: "sql"`), ou um bloco `sql` roda com `SET LOCAL row_security = off` (ou `SET row_security = off` em migrations
`without transaction`, com reset depois) tanto no `apply` quanto no `script`, com ou sem `force: true` declarado no
schema. Uma migration só de DDL mantém o texto dela, e um dono de tabela sem `FORCE` não vê diferença.
Com `row_security = off`, o PostgreSQL falha de forma explícita (`42501`) em vez de tocar zero linhas em silêncio: para um
bloco `sql` puro que toca uma tabela forçada, para uma instrução de dados ou um preenchimento que atinge uma tabela cujo
`FORCE` foi definido fora do schema (ou que virou `external`), para uma role que executa a migration sem ser dona da
tabela nem `BYPASSRLS` (nem superuser) sobre **qualquer** tabela com policy — com ou sem `force: true` —, e para um bloco
`sql` existente que troca para uma role assim com `SET ROLE` e lê ou grava uma tabela com policy. DDL como
`CREATE INDEX CONCURRENTLY` continua funcionando. A saída quando o `42501` interrompe uma migration é executar as
migrations como o dono da tabela ou como uma role com `BYPASSRLS`. Dentro de um bloco `postgres::sql`,
`SET [LOCAL] row_security = on` dura até o fim daquele bloco — deixando o bloco executar os próprios comandos sob uma
policy que admite a role —, e o Goodb restaura `row_security = off` no fim do bloco, antes da próxima mudança, tanto no
`apply` quanto no `script` (com ou sem transação). Os preenchimentos de coluna, os acréscimos de chave estrangeira e as
instruções de dados `.goml` (`update`, `insert`, `delete`) do próprio Goodb sobre uma tabela forçada declarada suspendem e
restauram condicionalmente o `FORCE ROW LEVEL SECURITY` dentro da transação da migration (tanto no `apply` quanto no
`script`) só quando `pg_class.relforcerowsecurity` é verdadeiro e a role atual não tem `SUPERUSER` nem `BYPASSRLS`, de modo
que toda linha é alcançada, uma falha faz rollback com a tabela ainda forçada, uma tabela sem `FORCE` continua sem ele, e
um não dono que executa a migration com `BYPASSRLS` e grants não falha com "must be owner". O SQLite ignora
`postgres::policy` (com ou sem `force: true`), e recusa a migration que traz uma `policy`.

## Funções que defaults, índices e views chamam

Um [default dado por uma função](schema-basics.md#um-default-dado-por-uma-função) está em uma migration com a declaração da
função dele, que o `create` escreve antes do que a chama, e também um
[índice sobre uma função](types-and-constraints.md#um-índice-sobre-uma-função), e uma `view` cuja query chama uma:

<!-- example:goml
create module app;
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
create function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7"

create entity Product { id: Uuid @primary @default(uuidv7()) }
```

| Comando | O que faz |
| --- | --- |
| `create function f(…): T = "name"` | Declara a função, escrita como em um schema. Não executa nada no banco |
| `alter function f(…): T = "name"` | Declara de novo, inteira; as colunas que a chamam são definidas de novo, e um índice ou uma view que a chama é criado de novo |
| `drop function f` | Remove a função, quando nenhum default, nenhum índice e nenhuma view a chama |

Um default de uma migration cita o módulo da função dele quando não é o da entidade, já que uma migration não tem traits:
`@default(platform.uuidv7())`. `create function` vem antes do que a chama, `alter function` e `drop function` respondem aos
chamadores de todos os módulos, e `rename module` muda as chamadas junto com o módulo.
Uma view responde pelo que chama no fim da migration, então `alter function` e `alter view` podem estar em um mesmo
arquivo. Como acontece com as entidades que ela lê, uma view que cita a função de um módulo renomeado é alterada na mesma
migration.

O `create` escreve uma função junto com o primeiro default, índice ou view que a chama, e deixa o `drop function` para
você, como comentário. Uma que mudou para outro módulo do schema, a mesma função no banco, é a exceção: o `create` escreve
`drop function` para a declaração antiga quando nenhum default, nenhum índice e nenhuma view a chama.
[`@pure`](custom-types-and-database-features.md#uma-função-pura) faz parte da declaração, como em `create @pure function tax(amount: Int): Int = "tax"`, e o `alter` também o
escreve. Onde um arquivo tem a função, o `create` escreve um `alter` quando ele entra ou sai. Nada é executado para um índice,
e uma view cujo SQL muda com isso é criada de novo.
A migration que tira o último membro dela, deixando só o que foi mantido para chamá-la, pergunta com `todo`; onde só o que
foi mantido já a chamava, o `create` não escreve nada até que nada mais chame. Uma assinatura nova de uma função que um
default chama é também um comentário: ordene-a junto com a mudança do default.
Uma que só views chamam é escrita, com as views que mudam.

`select distinct (…)` em uma view é a chamada de uma `function distinct` onde o módulo tem uma naquele comando, como no
build, e valores distintos nos outros lugares. Assim, um schema que passa a declará-la recebe um `alter view`, mesmo que o
texto da view seja o mesmo. Um arquivo em que a função não pode ser chamada assim, por receber outro tipo, tem ali valores
distintos, como tinha antes de as views poderem chamar funções. Só uma view acima do que ela nomeia no mesmo arquivo é
sempre a chamada: onde a função não aceita o valor dela, o arquivo é recusado, e a view vai para baixo.

Para um schema que não declara mais a função enquanto as migrations ainda a têm, o `create` não grava nenhum arquivo e diz
isso sobre a view (`ORM688`), e o `status` diz isso no lugar do drift. Dê um nome ao valor, como em
`let value = (s.amount + 1) * 2 select distinct value`, e execute o `create` de novo. Onde os parênteses contêm o valor
inteiro e ele começa com um nome, `select distinct s.amount` sem eles é o mesmo; nos outros casos seria outro valor. Uma
view que as migrations criaram recebe um `alter view`, que mantém o dono, os privilégios e os comentários dela, e o
`drop function distinct` pode vir em seguida. Para manter o schema como está, escreva um arquivo à mão (`create --empty`)
com `drop view`, `drop function distinct` e `create view`, nesta ordem, e conceda de novo os privilégios da view.

O mesmo vale para um nome [da linguagem](queries.md#as-funções-da-linguagem): `lower(s.name)` em uma view é a chamada de uma
`function lower` onde o módulo tem uma, e a da linguagem nos outros lugares. Onde o schema abre mão da própria
`function lower`, escreva `std.lower(s.name)` na view e execute o `create` de novo. Um índice, um `unique` e um `@default`
ficam como estão no schema: o `create` escreve `std.lower(name)` e `std.now()` na migration enquanto a função existir ali.

A própria função precisa estar no banco antes da coluna: coloque o bloco `sql` que a cria acima do comando que a usa, no
mesmo arquivo ou em um anterior. Um membro obrigatório com um default assim é acrescentado a uma tabela com linhas sem
`todo`, e a função é chamada para cada linha. No SQLite, a tabela é reconstruída para isso, e o `apply` não tem função da
sua aplicação: uma função que não é do SQLite interrompe a migration, sem nada mudado, quando a tabela tem linhas.
Acrescente o membro como opcional, preencha-o a partir do seu programa e torne-o obrigatório em uma migration posterior.

## Funções que estão faltando

No PostgreSQL, o `status` diz quais [funções que o schema declara](custom-types-and-database-features.md#funções-do-banco-de-dados)
o banco não tem, por nome e tipos dos parâmetros, e o `status --check` falha por causa delas. Ele pede ao banco que
resolva cada chamada, sem executá-la, então precisa do projeto e de uma conexão. O `apply` não faz o build de nenhum
projeto por conta própria; com `--project`, ele termina dizendo o mesmo como um aviso.

## Scripts para outra ferramenta

```bash
goodb migration script --provider postgres --from 3 > deploy.sql
psql -v ON_ERROR_STOP=1 -f deploy.sql
```

Cada migration é um bloco que se registra e se recusa a rodar duas vezes, ou sem a anterior. Um script do SQLite é para
`sqlite3 -bail`. Um script não consegue olhar dentro de um banco, então recusa uma reconstrução de tabela do SQLite
(`ORM243`): aplique essa com o `apply`, ou execute o seu próprio SQL e registre-a com `mark --applied`.

## Duas branches

Duas branches que acrescentam uma migration cada entram em conflito em `migrations.lock`. Mantenha as duas linhas ao
resolvê-lo, ou fique com as da outra branch, e então:

```bash
goodb migration rebase --onto main
```

Ele lê o lock de `main` no Git (sem `--onto`, o da branch padrão de `origin`, como ela foi obtida por último), numera os
seus arquivos depois daqueles, faz o replay de tudo e só então os renomeia. Quando o replay falha, ele cita os dois
arquivos e as linhas, e não muda nada. Se parar no meio do caminho, execute-o de novo. Sem Git, `rebase --move <name>`
coloca uma migration depois de todas as outras.

## Um banco que já tem as tabelas

Veja [`baseline`](existing-databases.md#migrations-o-baseline). `mark <migration> --applied` registra uma migration sem
executá-la, e `--forget` remove o registro dela. Nenhum dos dois olha o banco. O `--forget` é recusado, e nada muda, quando
o histórico que sobraria não passa no replay: a recusa cita as migrations registradas depois daquela, e elas são
esquecidas primeiro, da última para trás. O último registro, e um sem arquivo, sempre podem ser esquecidos.
Uma migration de uma versão anterior do Goodb (um arquivo `.json`) não é lida: derrube a tabela de histórico dela e assuma
o banco com `baseline`. `mark --converted` registra de novo os
[arquivos convertidos](#atualizando-a-sintaxe-em-migrations-aplicadas). Nenhum dos comandos cria um banco SQLite: um
caminho sem arquivo é recusado, e também um banco em memória, que perderia o registro.

### Atualizando a sintaxe em migrations aplicadas

Um `;` no fim de uma linha continua aceito, então arquivos `.goml` aplicados que terminam os comandos com `;` mantêm o
hash e não precisam de mudança. Se um arquivo `.goml` aplicado usa uma forma que uma versão mais nova removeu (como
vírgulas dentro de `{ … }`, annotations de entidade fora de `rules`, `Target(a: b)`, `std::now()`, ou uma instrução de dados que grava
ou compara uma referência diretamente, como `t.boss = 1` ou `t.boss == 1`), converta-o com `tooling/convert-annotations` e
atualize `migrations.lock` com `goodb migration lock`. Onde o conversor não consegue saber a parte da chave de uma
referência (por exemplo, uma chave composta com várias partes próprias, ou uma entidade alvo declarada fora da pasta), ele
imprime uma nota naquela linha para você reescrevê-la à mão como `t.ref.<part> = …` (ou `t.ref.<part> == …`), mantendo
`t.ref = null` como está.
Depois, em cada banco que aplicou um arquivo convertido, registre-o de novo:

```sh
goodb migration mark --converted --connection "…"
```

Execute-o antes de qualquer `apply`: até lá, o `apply` para com `ORM240` e não executa nada, nem uma migration nova. Um
deploy que executa só o `apply` precisa deste comando antes dele uma vez, em cada banco que tem um histórico; em um banco
novo não há o que registrar, e ele é recusado.

Ele pega toda migration aplicada cujo arquivo tem outro hash (`ORM240`) e grava o hash novo no registro dela. Nada é
executado no banco, a ordem e as datas do histórico ficam, e nenhuma migration fica pendente em momento algum. Todos são
gravados em uma só transação, sob o lock que o `apply` obtém, ou nenhum.

Antes, ele demonstra que nada mudou: o histórico guarda o SQL que cada migration executou, e o SQL do arquivo convertido,
para o mesmo banco, precisa ser esse. Quando um difere, nada é registrado até que você
[a aceite pelo nome](#outro-sql-nesta-versão), e a mensagem mostra os comandos que diferem. Onde o SQLite reconstrói uma tabela, o que rodou foi decidido pelo banco, então os arquivos são
executados em um banco vazio em memória, que não consegue anexar nenhum arquivo, e o que essa execução grava é comparado
(o maior número que uma tabela reconstruída tinha dado fica de fora). Um CRLF é lido como um LF, como no hash, então outro
checkout não é uma mudança.

O que não gera SQL neste banco não é comparado, como `adopt`, os comandos de um `declare` e os blocos de outro banco.
Olhe o diff dos seus arquivos antes de registrá-los.

Ele recusa, e não grava nada, quando:

- não há histórico onde ele procura, ou o histórico não tem migration: confira a conexão e `--history-schema`;
- um registro não tem arquivo (`ORM241`);
- uma migration foi registrada sem SQL, por `mark --applied` ou `baseline`. Veja o que mudou no arquivo dela, e então
  aceite-a como está, pelo nome: `--accept init,add_email`. O histórico continua sem o SQL dela, então o próximo
  `mark --converted` pergunta de novo;
- o SQL de um arquivo não é o que rodou: [olhe os dois, e aceite-a pelo nome](#outro-sql-nesta-versão);
- uma reconstrução não pode ser reproduzida em um banco vazio, como quando um bloco `sql` falha ali ou precisa do que só o
  seu banco tem. Um `VACUUM` em um bloco `sql` antes da reconstrução também falha ali. Onde ela roda e dá outro SQL,
  porque o banco tem um índice ou um trigger que nenhuma migration cria, ou porque uma coluna com um default calculado foi
  acrescentada a uma tabela com linhas, é uma diferença como a de cima;
- uma migration remove uma constraint pelo nome e o SQL que rodou não mostra aquele `DROP CONSTRAINT` daquela tabela: ela
  não estava lá, a tabela foi reconstruída, ou a linha é nova no arquivo. Também a de uma constraint que nenhuma
  migration cria, onde o SQLite precisa da execução em um banco vazio.

O `--accept` não resolve nenhum dos outros casos, e um nome que não precisa ser aceito é um erro.

#### Outro SQL nesta versão

Uma versão mais nova pode escrever outro SQL para o mesmo arquivo, como para uma view cuja soma agora é calculada uma só
vez. O `mark --converted` não consegue distinguir isso de uma mudança sua, então mostra cada comando que difere, como foi
aplicado e como é no arquivo agora, e o comando que aceita a migration:

```sh
goodb migration mark --converted --accept add_totals --connection "…"
```

Onde o arquivo tem uma mudança sua, restaure-o, e escreva uma migration nova. Onde só a versão difere, aceite-a. As
diferenças são mostradas de novo, e o histórico guarda o SQL desta versão dali em diante, então o próximo
`mark --converted` não precisa de `--accept` para ela. As outras migrations continuam sendo comparadas. Quando várias
precisam, por isso ou por não terem SQL, o comando cita todas: olhe cada uma antes de executá-lo.

Ele não executa nada no banco. Uma view, um índice ou um check feito com o SQL antigo fica como está, e
`goodb migration status` diz se uma view ou um índice ainda é o que o schema diz. Ele não compara a condição de um check.

#### À mão

Para o que o `mark --converted` recusa e o `--accept` não aceita, quando você sabe que nada mudou, registre de novo o histórico, uma migration por vez, o que
não toca em nenhuma tabela e em nenhuma linha. Não comece enquanto o `status` der `ORM241` para um registro sem arquivo: o
`mark --applied` não consegue registrar esse de novo.

1. Da última migration registrada até a primeira convertida, execute `goodb migration mark <name> --forget` para cada uma,
   convertida ou não.
2. Execute `goodb migration mark <name> --applied` para cada uma delas, na ordem dos arquivos.

Não execute nenhum `apply`, nem um deploy que o faça, até que todas estejam marcadas de novo. O `mark --applied` registra
uma migration depois das já registradas, então uma convertida não pode voltar antes de uma posterior que precisa dela, e o
histórico só mantém a ordem quando as posteriores também são esquecidas. Uma migration esquecida fica pendente: o `apply`
poderia executá-la uma segunda vez e inserir os dados dela de novo.

Com `0001_init`, `0002_add_email`, que precisa de `0001_init`, e `0003_add_tag` aplicadas, e só `init` convertida:

```sh
goodb migration mark add_tag --forget
goodb migration mark add_email --forget
goodb migration mark init --forget

goodb migration mark init --applied
goodb migration mark add_email --applied
goodb migration mark add_tag --applied
```

Indique o banco como no `apply`, com `--connection`.

## Status no CI

```bash
goodb migration status --check --strict
```

Sem uma conexão, ele olha os arquivos e, quando há um projeto, o drift. Ele termina com 1 quando algo divergiu, com
`--check` também quando algo está pendente ou tem drift, quando uma função declarada está faltando, ou quando não foi
possível olhar o drift. Com `--strict`, termina com 1 também quando dá um aviso ou um erro, como um `todo` deixado em um
arquivo, outra policy permissiva em uma tabela do PostgreSQL, uma constraint `NOT VALID` no PostgreSQL, um hash
desatualizado em `migrations.lock`, um arquivo SQLite que não existe, ou um bloco `sql` que fica de fora ou roda em outra
ordem, e uma linha a mais na saída de erro diz isso. O `status` só lê: não obtém lock nem cria tabela, então responde
enquanto um `apply` roda. Ele também não cria um arquivo SQLite que não existe: para um caminho, ele avisa e diz que tudo
está pendente; para uma URI `file:` ou `|DataDirectory|`, ele falha.

Junto com o histórico de migrations, o `status` confere no catálogo do banco real as policies (`ORM554`), os índices
(`ORM574`), as regras de exclusão e as chaves referenciadas das chaves estrangeiras (`ORM598`) e as constraints (`ORM645`)
declaradas pelas migrations aplicadas (inclusive tabelas de coleção; entidades `external` ficam de fora, exceto as colunas
delas, via `ORM436`). Chaves primárias e constraints `@unique` são casadas pelas colunas em ordem, e chaves estrangeiras
pelas colunas locais, pela tabela alvo e pelas colunas alvo, então uma constraint que coincide com outro nome não é
relatada como faltando. No PostgreSQL, uma chave primária ou `@unique` que o banco tem como `DEFERRABLE`, não importa o que
o `INITIALLY` dela diga, é outra e é relatada junto, e assim também um
[`postgres::no_overlap`](#períodos-que-não-se-sobrepõem). Checks (`@check`, `@one_of`, `@length`, `@min`, …, e os específicos de
banco `@postgres::check` / `@sqlite::check`) são casados só pelo nome — o texto da expressão nunca é comparado, e um check
faltando vem com a nota de como fixar um existente com `name:`, ou no PostgreSQL
[como renomeá-lo](existing-databases.md#um-check-que-tem-outro-nome). Cada constraint faltando é relatada como `Diverged`
(`ORM645`) com o comando `ALTER TABLE … ADD CONSTRAINT` do PostgreSQL ou as instruções de reconstrução de tabela do SQLite
que a restauram; `apply` e `baseline` imprimem os mesmos achados como avisos ou notas, sem recusar. Uma tabela ou uma
coluna das migrations aplicadas que não está no banco é informada em uma linha por tabela, com a migration que a criou
(`ORM665`, `Diverged`), e nada mais se diz sobre ela: nenhuma policy, índice, regra de exclusão ou constraint. O que uma
tabela que existe perdeu junto com ela continua sendo informado como próprio dela: uma chave estrangeira para uma tabela
que sumiu, ou uma policy que lia uma coluna que sumiu. Nenhum `CREATE TABLE` é escrito: cabe a você saber se os dados
sumiram ou se o script nunca rodou. O `mark --applied` registra sem procurar as tabelas, então o `status` informa isso
também depois dele. No PostgreSQL, uma constraint que existe como `NOT VALID` produz um aviso (que faz o `--strict`
falhar) com o comando `ALTER TABLE … VALIDATE CONSTRAINT`. Com um projeto, uma função [`@pure`](custom-types-and-database-features.md#uma-função-pura) que o banco tem como
`VOLATILE` também produz um, com o comando `ALTER FUNCTION … STABLE`; o `--check` não falha por ela, e o `apply --project`
termina com o mesmo aviso. Tipos de coluna, nulabilidade, defaults, expressões de check e
constraints a mais presentes só no banco não são comparados, então outras mudanças feitas por `sql` ou à mão passam sem
ser vistas.

Quando não há `--project` e a pasta atual não contém exatamente um projeto, o `status` continua funcionando, e diz
`Drift: not checked`.

## Códigos de saída

`0` quando o comando fez o que foi pedido, inclusive o `status` com `Pending`, `Drift` ou avisos (sem `--check` nem
`--strict`): leia a linha `State:`.
`130` quando foi cancelado. Qualquer outro código vem com uma mensagem na saída de erro: um comando ou uma opção
desconhecida, uma conexão faltando, um projeto que não pode ser encontrado, construído ou carregado, uma pasta de
migrations que não existe, um banco que não pode ser alcançado, um comando recusado, um histórico `Diverged`, ou um aviso
ou um erro com `status --strict`.

## O que a ferramenta não consegue carregar

| Mensagem | O que fazer |
| --- | --- |
| `has no Goodb schema` | Execute para o projeto que tem os arquivos `.goql`, ou para um que o referencie |
| `was built against Goodb.Abstractions …` | Instale a mesma versão do `Goodb.Tool` dos pacotes do Goodb do projeto (ou a partir do mesmo código-fonte, no desenvolvimento local) |
| `was built with Goodb.Abstractions …`, `may have been built with another version of Goodb` | Faça o build do projeto, ou do que é citado, de novo com pacotes da versão da ferramenta |
| `which the tool cannot load` | O projeto tem como alvo um .NET mais novo que aquele em que a ferramenta roda, ou não é .NET |

A conferência do `Goodb.Abstractions` compara as versões com a parte de pré-lançamento, então `0.1.0-alpha.1` não é
`0.1.0-alpha.2`. O commit de onde um build vem não é comparado: builds do código-fonte que dão a mesma versão não são
distinguidos, então instale a ferramenta de novo quando atualizar o código-fonte. Um assembly construído antes de o schema
levar o texto `.goql` dele é recusado: faça o build dele de novo.

## Limites

- Não há down migrations.
- O `baseline` compara as tabelas e colunas que as migrations criam pelo nome, não pelo tipo, exceto uma coluna que
  [o banco calcula](#membros-calculados-que-a-tabela-guarda). As de
  [entidades externas](#entidades-externas) e de [views externas](#views-externas) são comparadas pelo tipo também.
- Um script não consegue reconstruir uma tabela do SQLite, nem remover uma constraint pelo nome no SQLite.
