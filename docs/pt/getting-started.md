<script setup>
import { onMounted } from 'vue';
import { redirectFromHash } from '../.vitepress/redirect.mjs';

const anchors = {
  "instalação": "getting-started#1-crie-um-projeto",
  "empacotando-a-partir-do-código-fonte": "../contributing/index#packing-from-sources",
  "build-do-repositório": "../contributing/index#build-and-test-the-repository",
  "use-o-exemplo-existente": "../contributing/index#use-the-existing-sample",
  "defina-um-schema": "getting-started#2-escreva-um-arquivo-goql",
  "escreva-uma-mutation": "getting-started#2-escreva-um-arquivo-goql",
  "escreva-uma-query": "getting-started#2-escreva-um-arquivo-goql",
  "chame-a-superfície-gerada": "getting-started#4-chame-as-duas-em-programcs"
};

onMounted(() => redirectFromHash(anchors));
</script>

# Primeiros passos

Este guia leva você de uma pasta vazia até uma linha lida do banco de dados. Ele começa com SQLite, para que nada precise ser instalado além do .NET SDK, e depois mostra as três linhas que mudam para o PostgreSQL.

O Goodb é publicado no nuget.org como pré-lançamento **alpha**: a linguagem e a API ainda mudam entre versões.

## Pré-requisitos

- .NET 10 SDK ou posterior (os pacotes têm como alvo `.NET 10` e também funcionam em `.NET 11`).

## 1. Crie um projeto

Crie um projeto de console e adicione o pacote do provider SQLite:

```sh
mkdir HelloGoodb
cd HelloGoodb
dotnet new console
dotnet add package Goodb.Provider.Sqlite --prerelease
```

Diga então no projeto em quais bancos o schema roda, num `<PropertyGroup>` de `HelloGoodb.csproj`:

```xml
<GoodbDatabases>Sqlite</GoodbDatabases>
```

A propriedade é obrigatória onde o projeto tem arquivos `.goql` (`ORM680`): `PostgreSql`, `Sqlite`, ou os dois como `PostgreSql;Sqlite`.

Cada provider traz `Goodb.Core`, `Goodb.Abstractions` e `Goodb.SourceGeneration` transitivamente. Todo arquivo `.goql` do projeto é compilado automaticamente em tipos C#, métodos de extensão de sessão e SQL fixo em tempo de build.

## 2. Escreva um arquivo `.goql`

Crie `schema/app.goql` com uma entidade, uma mutation e uma query:

```goql
module app

entity User {
  id: Uuid @primary
  email: String(254) @unique
}

mutation create_user(id: Uuid, email: String) {
  insert User u {
    u.id = id
    u.email = email
  }
}

query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

- `module app` nomeia o schema do banco de dados e o segmento do namespace gerado.
- Cada item termina em quebra de linha (ou `;` entre dois itens na mesma linha); as annotations vêm depois do tipo.
- `create_user` gera `session.CreateUser(…)` e `user_by_email` gera `session.UserByEmail(…)`.
- `select one` dá o usuário, ou `null` quando não há nenhum. Compila porque `email` é `@unique`; sem `one`, uma query dá uma
  lista ([uma linha no máximo](guides/queries.md#uma-linha-no-máximo-select-one)).

## 3. Crie e aplique a primeira migration

Instale a ferramenta de linha de comando `goodb` uma vez:

```sh
dotnet tool install --global Goodb.Tool --prerelease
```

Gere a migration inicial a partir do seu schema e aplique-a em um arquivo SQLite local:

```sh
goodb migration create --name init
goodb migration apply --connection "Data Source=app.db"
```

O `create` grava `migrations/0001_init.goml` e `migrations/migrations.lock`; mantenha os dois no controle de versão.

## 4. Chame as duas em `Program.cs`

Substitua `Program.cs` por código que insere um usuário e o lê de volta:

```csharp
using Goodb.Provider.Sqlite;
using HelloGoodb.Schema.App;

const string connectionString = "Data Source=app.db";

await using var factory = GoodbSqlite.CreateSessionFactory(connectionString);

var id = Guid.CreateVersion7();

await using (var session = await factory.OpenSessionAsync())
{
    await session.CreateUser(id, "ada@example.com");
}

await using (var session = await factory.OpenSessionAsync())
{
    var user = await session.UserByEmail("ada@example.com");
    Console.WriteLine(user?.Email);
}
```

Os namespaces gerados seguem `PascalCaseEachPart(RootNamespace + schema folders + module)`, resultando em `HelloGoodb.Schema.App` aqui.

## 5. Execute

```sh
dotnet run
```

A saída é:

```text
ada@example.com
```

## Mudando para o PostgreSQL

O arquivo `.goql` e as migrations continuam iguais. Troque o pacote do provider:

```sh
dotnet remove package Goodb.Provider.Sqlite
dotnet add package Goodb.Provider.PostgreSql --prerelease
```

Diga o novo banco em `HelloGoodb.csproj`, sem o que o PostgreSQL é recusado (`PostgreSql;Sqlite` mantém os dois):

```xml
<GoodbDatabases>PostgreSql</GoodbDatabases>
```

É preciso um servidor PostgreSQL com um banco de dados vazio, que o `goodb` não cria:

```sql
create database hello_goodb;
```

Aplique a migration existente no PostgreSQL:

```sh
goodb migration apply --connection "Host=localhost;Database=hello_goodb;Username=postgres;Password=postgres"
```

Altere três linhas em `Program.cs`:

```csharp
using Goodb.Provider.PostgreSql;
// ...
const string connectionString = "Host=localhost;Database=hello_goodb;Username=postgres;Password=postgres";

await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
```

## Opções do projeto

- **Schemas em uma biblioteca de classes**: uma biblioteca que tem apenas arquivos `.goql` não precisa de driver de banco — adicione `Goodb.Abstractions` e `Goodb.SourceGeneration` nela, e o pacote do provider na aplicação. Defina `<EnableDefaultGoodbItems>false</EnableDefaultGoodbItems>` para listar arquivos `.goql` manualmente em `<AdditionalFiles>` ([nomes e código gerado](guides/naming-and-generated-code.md)).
- **Os bancos de um schema**: `<GoodbDatabases>` os lista, `PostgreSql;Sqlite` para os dois. Com um só, as validações que existem apenas para o outro deixam de ser feitas ([os bancos de um projeto](guides/custom-types-and-database-features.md#os-bancos-de-um-projeto)).
- **Mantendo o `goodb` na mesma versão**: a versão do `Goodb.Tool` precisa acompanhar a dos pacotes do Goodb referenciados pelo projeto; atualize-o junto com os pacotes usando `dotnet tool update --global Goodb.Tool --prerelease` ([migrations](guides/migrations.md)).

## Para onde ir depois

- [Fundamentos do schema](guides/schema-basics.md), [tipos, constraints e índices](guides/types-and-constraints.md) e [referências e coleções](guides/references-and-collections.md)
- [Queries](guides/queries.md), [shapes, joins e subqueries](guides/shapes-joins-and-subqueries.md) e [mutations](guides/mutations.md)
- [Sessões e transações](guides/sessions-and-transactions.md) e [multi-tenancy](guides/multi-tenancy.md)
- [Migrations](guides/migrations.md) e [testes contra um PostgreSQL real](guides/testing.md)
- [Nomes e código gerado](guides/naming-and-generated-code.md) e [diagnósticos](../diagnostics/index.md) (em inglês)
- [Language server no Zed](guides/language-server-zed.md)
- [Status das funcionalidades](../status.md) e [benchmarks](../benchmarks/index.md) (em inglês)
