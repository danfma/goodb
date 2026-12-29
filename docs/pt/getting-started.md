# Primeiros passos

Este guia vai da instalação dos pacotes até a primeira query. As seções "Build do repositório" e "Use o exemplo existente" tratam
de um checkout local, em que os projetos referenciam uns aos outros.

## Pré-requisitos

- .NET 11 SDK, para este repositório. O `global.json` atualmente especifica o SDK `11.0.100` com roll-forward `latestFeature`.
- Docker, se você quiser executar os testes do provider PostgreSQL.
- Uma connection string do PostgreSQL, se você quiser que o exemplo quickstart faça o ciclo completo com um banco de dados.

## Instalação

O Goodb é publicado no nuget.org como pré-lançamento **alpha**: a linguagem e a API ainda mudam entre versões.

Em um projeto para .NET 10 ou .NET 11 (`net10.0`, `net11.0`), adicione o pacote do provider do seu banco de dados:

```sh
dotnet add package Goodb.Provider.PostgreSql --prerelease
# or for SQLite:
dotnet add package Goodb.Provider.Sqlite --prerelease
```

Cada provider traz `Goodb.Core`, `Goodb.Abstractions` e `Goodb.SourceGeneration` transitivamente — inclusive para projetos que referenciem o seu. Todo arquivo `.goql` do projeto é compilado automaticamente. Defina `<EnableDefaultGoodbItems>false</EnableDefaultGoodbItems>` para listar os arquivos manualmente em `<AdditionalFiles>`, ou adicione um arquivo a `DefaultItemExcludes` para deixar só aquele de fora.

Uma biblioteca que tem apenas schemas não precisa de driver de banco de dados: adicione `Goodb.Abstractions` e `Goodb.SourceGeneration` nela, e o provider na aplicação:

```sh
dotnet add package Goodb.Abstractions --prerelease
dotnet add package Goodb.SourceGeneration --prerelease
```

O comando `goodb`, para migrations, é uma .NET tool (`Goodb.Tool`, que inclui `Goodb.Migrations`, `Goodb.Language` e os dois providers):

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

A partir de uma pasta de projeto com arquivos `.goql`, crie e aplique a primeira migration:

```sh
goodb migration create --name init
goodb migration apply --connection "Data Source=app.db"    # or a PostgreSQL connection string
goodb migration status --connection "Data Source=app.db"
```

O `create` grava `migrations/0001_init.goml` e `migrations/migrations.lock`; mantenha os dois no controle de versão. O [guia de migrations](../guides/migrations.md) (em inglês) traz o restante.

Um projeto que roda apenas no PostgreSQL pode definir `<GoodbDatabase>PostgreSql</GoodbDatabase>`, o que remove as [regras que existem para o SQLite](../guides/custom-types-and-database-features.md#a-schema-that-runs-on-postgresql-alone) (em inglês). Os comandos acima que usam `app.db` passam a ser recusados.

O [language server](../guides/language-server-zed.md) (em inglês) para editores, `Goodb.LanguageServer`, está no nuget.org a partir da `0.1.0-alpha.2`. O `Goodb.Spatial.PostgreSql`, um pacote PostGIS ainda vazio, **ainda não foi publicado**.

### Empacotando a partir do código-fonte

Se você estiver trabalhando no próprio Goodb e quiser testar alterações locais como pacotes, empacote em uma pasta local:

```sh
dotnet pack Goodb.slnx -c Release -o "$PWD/feed"
```

Coloque um `nuget.config` ao lado de `feed` (acima do projeto de teste) mapeando `Goodb.*` para `feed`:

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

Depois de reempacotar código alterado com a mesma versão, apague as pastas `goodb.*` em cache na pasta global de pacotes (`dotnet nuget locals global-packages --list`).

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

<!-- example:name schema -->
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

Regras importantes para começar:

- `module app;` mapeia o módulo para o schema do banco de dados e para o segmento do namespace gerado.
- Os membros usam `name: Type`, seguido de `;`, com as annotations antes do `;`: `id: Uuid @primary;`.
- Os value types são escritos em PascalCase: `Uuid`, `String`, `Int`, `DateTime` e os demais em [fundamentos do schema](../guides/schema-basics.md#value-types) (em inglês).
- Os membros são obrigatórios por padrão.
- `?` marca um valor opcional.
- `author: User` é uma referência única. A entidade em C# guarda a chave tipada dela, `UserKey Author` (`post.Author.Id`), sem `AuthorId` solto.
- `posts: Set<Post>` é uma coleção de relacionamento. Uma query a lê ao nomeá-la no shape que seleciona.

Mais detalhes: [fundamentos do schema](../guides/schema-basics.md), [tipos, constraints e índices](../guides/types-and-constraints.md) e [referências e coleções](../guides/references-and-collections.md) (em inglês).

## Escreva uma mutation

As units de escrita ficam em arquivos `.goql` e usam `mutation`:

<!-- example:uses schema -->
```goql
module app

mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

Essa unit gera um método C# chamado `CreateUser`. A inferência do resultado de um insert e as opções de `returning` estão em [mutations](../guides/mutations.md) (em inglês).

## Escreva uma query

As units de leitura usam `query`:

<!-- example:uses schema -->
```goql
query users_by_email(email: String) {
  from u in User
  where u.email == email
  select u
}
```

Essa unit gera um método C# chamado `UsersByEmail`. O shape selecionado é uma entidade `User` completa.

Queries de projeção selecionam exatamente os campos pedidos:

<!-- example:uses schema -->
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
    foreach (var user in await session.UsersByEmail("ada@example.com"))
    {
        Console.WriteLine(user.Email);
    }
}
```

Os namespaces gerados usam `PascalCaseEachPart(RootNamespace + schema folders + module)`. No exemplo, o namespace gerado é `Goodb.Sample.Quickstart.Schema.App`.

Mais detalhes: [nomes e código gerado](../guides/naming-and-generated-code.md) (em inglês).
