# Primeiros passos

Este guia vai da instalação dos pacotes até a primeira query. As seções "Build do repositório" e "Use o exemplo existente" tratam
de um checkout local, em que os projetos referenciam uns aos outros.

## Pré-requisitos

- .NET 10 SDK, para este repositório. O `global.json` atualmente especifica o SDK `10.0.201` com roll-forward `latestFeature`.
- Docker, se você quiser executar os testes do provider PostgreSQL.
- Uma connection string do PostgreSQL, se você quiser que o exemplo quickstart faça o ciclo completo com um banco de dados.

## Instalação

Os pacotes **ainda não foram publicados**: eles não estão no nuget.org. Gere os pacotes a partir do código-fonte, em uma pasta:

```sh
git clone https://github.com/danfma/goodb.git
dotnet pack goodb/Goodb.slnx -c Release -o "$PWD/feed"
```

Na pasta que contém `feed`, que também precisa estar acima do seu projeto, crie um `nuget.config` que obtenha os pacotes do
Goodb dali e de nenhum outro lugar. Sem esse mapeamento, um pacote que outra pessoa publique com um desses nomes poderia ser
instalado no lugar do seu. O `<clear />` deixa de fora todas as outras fontes que a sua máquina tem: adicione as que você precisar.

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="goodb" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="goodb">
      <package pattern="Goodb.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

Depois, em um projeto para .NET 10 ou .NET 11 (`net10.0`, `net11.0`), referencie o provider do seu banco de dados,
`Goodb.Provider.Sqlite` ou `Goodb.Provider.PostgreSql`:

```sh
dotnet add package Goodb.Provider.Sqlite --prerelease
```

A engine, as abstrações e o source generator vêm junto com ele, inclusive para um projeto que referencie o seu. Todo arquivo
`.goql` do projeto é compilado: não há nada para listar. Defina a propriedade `EnableDefaultGoodbItems` como `false` para
listar você mesmo os arquivos em `AdditionalFiles`, ou adicione um arquivo a `DefaultItemExcludes` para deixar só aquele
de fora.

Uma biblioteca que tem apenas um schema não precisa de um driver de banco de dados: nela, referencie `Goodb.Abstractions` e
`Goodb.SourceGeneration`, e referencie o provider na aplicação.

O comando `goodb`, para migrations, é uma .NET tool. Instale-o a partir da pasta daquele `nuget.config` ou de uma pasta
abaixo dela, como a do seu projeto:

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

A partir da pasta de um projeto com arquivos `.goql`, a primeira migration e o banco de dados que ela gera:

```sh
goodb migration create --name init
goodb migration apply --connection "Data Source=app.db"    # or a PostgreSQL connection string
goodb migration status --connection "Data Source=app.db"
```

O `create` grava `migrations/0001_init.goml` e `migrations/migrations.lock`; mantenha os dois no controle de versão. O
[guia de migrations](../guides/migrations.md) (em inglês) traz o restante.

O NuGet guarda o que já restaurou: depois de gerar pacotes de um código alterado com a mesma versão, apague as pastas
`goodb.*` da sua pasta de pacotes (`dotnet nuget locals global-packages --list` mostra qual é).

## Build do repositório

Na raiz do repositório:

```sh
./build.sh build
```

Se o repositório ainda não foi restaurado e o build informar que falta um `project.assets.json`, execute:

```sh
./build.sh restore
./build.sh build
```

Para a verificação local completa:

```sh
./build.sh all
```

A verificação completa executa testes de provider que precisam do Docker.

## Use o exemplo existente

O projeto de exemplo fica em:

```text
samples/Goodb.Sample.Quickstart/
```

Seu schema, suas mutations e suas queries estão em um único arquivo GoodbQL:

```text
samples/Goodb.Sample.Quickstart/schema/app.goql
```

Execute-o sem nenhum servidor de banco de dados: ele aplica o schema a um SQLite em memória, insere, carrega e consulta.

```sh
dotnet run --project samples/Goodb.Sample.Quickstart
```

Defina `GOODB_SAMPLE_DB` com uma connection string do PostgreSQL para executar as mesmas units no PostgreSQL:

```sh
GOODB_SAMPLE_DB="Host=localhost;Database=goodb;Username=postgres;Password=postgres" dotnet run --project samples/Goodb.Sample.Quickstart
```

A connection string exata depende da sua instalação local do PostgreSQL.

## Defina um schema

Módulos de schema usam arquivos `.goql`:

```goql
module app;

entity User {
  id: Uuid @primary;
  email: String;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  version: Int @concurrency;
}

entity Post {
  id: Uuid @primary;
  title: String;
  author: User;
}
```

Regras importantes para começar:

- `module app;` mapeia o módulo para o schema do banco de dados e para o segmento do namespace gerado.
- Os membros usam `name: Type`, seguido de `;`, com as annotations antes do `;`: `id: Uuid @primary;`.
- Os value types são escritos em PascalCase: `Uuid`, `String`, `Int`, `DateTime` e os demais no [guia de schema](../guides/goodbql-schema.md#value-types) (em inglês).
- Os membros são obrigatórios por padrão.
- `?` marca um valor opcional.
- `author: User` é uma referência única. A entidade em C# tem a chave dela, `AuthorId`.
- `posts: Set<Post>` é uma coleção de relacionamento. Uma query a lê ao nomeá-la no shape que seleciona.

Mais detalhes: [guia de schema GoodbQL](../guides/goodbql-schema.md) (em inglês).

## Escreva uma mutation

As units de escrita ficam em arquivos `.goql` e usam `mutation`:

```goql
module app;

mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

Essa unit gera um método C# chamado `CreateUser`. A inferência do resultado de um insert e as opções de `returning` estão em [queries e mutations](../guides/queries-and-mutations.md) (em inglês).

## Escreva uma query

As units de leitura usam `query`:

```goql
query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
}
```

Essa unit gera um método C# chamado `UsersByEmail`. O shape selecionado é uma entidade `User` completa.

Queries de projeção selecionam exatamente os campos pedidos:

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

Isso produz um tipo de resultado de projeção distinto, em vez de um `User` parcialmente preenchido.

## Chame a superfície gerada

O exemplo demonstra a entidade gerada e os métodos de extensão de sessão:

```csharp
await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);

await using (var session = await factory.OpenSessionAsync())
{
    await session.CreateUser(id, "ada@example.com", DateTime.UtcNow);
}

await using (var session = await factory.OpenSessionAsync())
{
    await foreach (var user in session.UsersByEmail("ada@example.com"))
    {
        Console.WriteLine(user.Email);
    }
}
```

Os namespaces gerados usam `PascalCaseEachPart(RootNamespace + schema folders + module)`. No exemplo, o namespace gerado é `Goodb.Sample.Quickstart.Schema.App`.

Mais detalhes: [nomes e código gerado](../guides/naming-and-generated-code.md) (em inglês).
