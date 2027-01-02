# Nomes e código gerado

O GoodbQL é escrito em um estilo familiar a bancos de dados, enquanto o C# gerado usa as convenções de nomes do .NET.

## De nomes de units a métodos

Os nomes de units em GoodbQL são em snake_case:

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String @unique;
  created_at: DateTime;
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

O método gerado é em PascalCase:

```csharp
session.UserByEmail("ada@example.com")
```

Da mesma forma, `create_user` vira `CreateUser`.

O nome de um [grupo](advanced-units.md#grupos) também é em snake_case. `group old_products` no módulo `shop` vira:

| Gerado | Nome |
| --- | --- |
| A propriedade da sessão | `session.OldProducts` |
| A `readonly struct` que guarda as units | `OldProductsGroup` |
| A classe que declara a propriedade | `ShopGroups` |
| Um tipo de resultado da unit `by_name` dele | `OldProductsByNameResult` |

## Entidades e membros

Entidades são escritas em PascalCase:

```goql
entity User {
  created_at: DateTime
}
```

Membros são escritos em snake_case e gerados como membros C# em PascalCase:

```csharp
user.CreatedAt
```

## Namespaces

Os namespaces gerados derivam de:

```text
PascalCaseEachPart(RootNamespace + schema folders + module)
```

Uma pasta cujo nome não é um identificador C# ainda dá um, de forma parecida com o que o MSBuild faz para o root namespace padrão de um projeto: cada caractere que um identificador não pode conter vira `_`, e uma parte que começaria com um dígito começa com `_`. Assim, os arquivos de `my folder (x)/` ficam em `….MyFolder_x_.<Module>`, e os de `2024/`, em `…._2024.<Module>`. Espaço, `_` e `-` apenas separam palavras, como em qualquer nome, e um ponto separa duas partes do namespace. Duas pastas que chegam ao mesmo nome compartilham o namespace.

Uma parte que é uma palavra reservada do C#, como a segunda de uma pasta `a.class/`, é escapada: o namespace é `….A.@class.<Module>`.

As pastas de schema são as que o arquivo tem na pasta do projeto. Um arquivo de fora dela, como um que dois projetos compartilham, tem as pastas do seu `Link`:

```xml
<AdditionalFiles Include="../Shared/billing.goql" Link="Shared/billing.goql" />
```

está em `<RootNamespace>.Shared.Billing`, para um módulo `billing`. Sem um `Link`, ou com um que seja um caminho absoluto ou saia do projeto com `..`, ele está em `<RootNamespace>.Billing`: as pastas da máquina nunca fazem parte de um namespace. Os pacotes do Goodb tornam o `Link` visível para o gerador; um projeto que referencia o gerador por conta própria declara `<CompilerVisibleItemMetadata Include="AdditionalFiles" MetadataName="Link" />`.

Um projeto aberto através de um link simbólico pode listar um arquivo pelo caminho real, que o compilador então tem ao lado daquele que o pacote adiciona. O gerador não lê o disco, então considera um arquivo de fora da pasta do projeto como um do projeto quando os dois têm o mesmo texto, o caminho externo termina com o caminho do outro no projeto e nenhum `Link` o coloca em outro lugar. Ele é lido uma vez, com o namespace do seu lugar no projeto. Com `EnableDefaultGoodbItems=false`, existe apenas o caminho real, que é um de fora.

O projeto dos primeiros passos usa:

```csharp
using HelloGoodb.Schema.App;
```

Dois módulos cujos nomes chegam ao mesmo namespace C#, como `app_x` e `appX` em uma mesma pasta, não podem declarar os dois uma entidade com o mesmo nome (`ORM131`).

## Acessibilidade dos tipos gerados

Os tipos gerados são `public`. Um projeto que mantém a persistência em um único assembly os torna `internal`:

```xml
<PropertyGroup>
  <GoodbAccessibility>internal</GoodbAccessibility>   <!-- public, the default, or internal -->
</PropertyGroup>
```

Vale para todo tipo gerado: entidades, chaves, records de resultado, valores de sessão, grupos e as classes de queries, mutations e grupos. Os membros deles continuam `public`, o que em um tipo `internal` significa: visíveis pelo assembly. Qualquer outro valor é o erro `ORM495`.

A parte de um tipo `partial` que você escreve diz `internal` ou nenhuma acessibilidade; `public partial class User` é então o erro `CS0262` do C#. O `goodb migration` funciona como antes.

Um tipo seu que `into` ou `@csharp` nomeia pode ser `public` ou `internal` quando os tipos gerados são `internal`. Com os `public`, ele precisa ser `public`: o C# recusa um `internal` onde um membro gerado o expõe (`CS0050`, `CS0051`, `CS0053`). Uma classe `converter:` separada de `@csharp` só é chamada dentro de corpos de métodos gerados, então pode ser `internal` no mesmo assembly mesmo quando os tipos gerados são `public`. Um record `public` seu não pode ter em um membro um tipo gerado que seja `internal`, pelo mesmo motivo.

Outro assembly que usava os tipos precisa que eles sejam `public`, ou de um `InternalsVisibleTo`.

A propriedade é de cada projeto: uma biblioteca com um schema e a aplicação que a usa a declaram cada uma por si. Os pacotes do Goodb a tornam visível para o gerador; um projeto que referencia o gerador por conta própria declara `<CompilerVisibleProperty Include="GoodbAccessibility" />`.

## Resultados de queries

`select u` retorna entidades completas e imutáveis, em uma lista. `select one u` retorna uma delas ou `null`
([uma linha no máximo](queries.md#uma-linha-no-máximo-select-one)):

<!-- example:uses user -->
```goql
query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

`select { ... }` retorna um tipo de projeção distinto, com exatamente os membros selecionados:

<!-- example:uses user -->
```goql
query user_contacts(since: DateTime) {
  from u in User
  where u.created_at >= since
  select {
    u.id
    u.email
  }
}
```

Essa projeção não é um `User` parcialmente carregado.

Os records dos resultados são `partial`, como as entidades, então um projeto pode acrescentar membros a eles. Declare a parte no namespace gerado do módulo. Um bloco `extension` do C# 14 acrescenta membros sem uma parte, também a partir de outro projeto:

```csharp
namespace MyApp.Schema.App;

public sealed partial record UserContactsResult
{
    public string Label => $"{Id}: {Email}";
}

public static class UserContactsExtensions
{
    extension(UserContactsResult contact)
    {
        public bool IsExample => contact.Email.EndsWith("@example.org", StringComparison.Ordinal);
    }
}
```

Um membro pode ter um tipo seu, que um [scalar com `@csharp`](custom-types-and-database-features.md#tipos-próprios-em-c) nomeia.

## Resultados de mutations

A inferência do resultado de uma mutation depende de `returning` estar escrito:

- Sem `returning`: contagem de linhas afetadas (`ValueTask<int>`) para todo comando (`insert`, `update`, `delete`, `insert` de lista e `matched by … else`). Nenhuma cláusula `RETURNING` é emitida.
- `returning alias`: shape da entidade completa.
- `returning alias.member`, ou outro valor da linha sozinho: shape escalar.
- `returning { ... }`: shape de projeção, com os nomes, os tipos e a nulabilidade de um `select { ... }` do mesmo.

Em `update` e `delete`, o resultado é uma lista desses shapes, com todas as linhas que mudaram, e com `returning one` é um único shape nullable. Em `else discard` e `else update … if` condicional (sem `else keep`), ele também é nullable. `null` significa que nenhuma linha correspondeu ([Returning](mutations.md#returning)). Em um binding `with`, um `insert` sem `returning` ainda vincula a chave primária inserida.

## Legibilidade do SQL gerado

Os métodos gerados carregam o SQL de tempo de build em raw string literals do C#. Isso mantém legíveis no código gerado os identificadores entre aspas:

```csharp
var statement = new global::Goodb.Abstractions.Querying.SqlStatement(
    """
    SELECT "id", "email" FROM "app"."user" WHERE "email" = $1
    """,
    writer => writer.Write(1, email));
```

A sintaxe de raw string muda a forma do literal C# gerado, não o valor do SQL.

Um projeto de [um único banco](custom-types-and-database-features.md#os-bancos-de-um-projeto) tem o SQL no método que o executa, como acima. Em um projeto com os dois, o arquivo dos métodos não tem nenhum: `AppQueries.app.g.cs` pega cada texto de `AppQueries.app.PostgreSql.g.cs` ou de `AppQueries.app.Sqlite.g.cs`, conforme o banco da sessão. O mesmo vale para mutations e para as classes que criam as tabelas.
