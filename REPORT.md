# Feature 042: funções do banco em GoodbQL

Branch `042-functions`, criada de `origin/main` (`8a520aae`), publicada em `28bd88ae`. Nenhum merge, nenhum PR.

## O que foi feito

- `specs/042-functions/spec.md`.
- Declaração `function nome(p: Tipo?): Tipo? = "schema.nome";`, ou um nome por banco: `postgres::"…", sqlite::"…"`.
- Chamada (`nome(…)` no módulo, `modulo::nome(…)` de outro) em `where`, `select`, `order by`, `let`, `join … on`,
  agregados, shapes, valores de `insert`/`update` e como argumento de outra chamada.
- Query sem `from`: `select f(…)` devolve o valor; `select { a = f(…) }` devolve um record `{Unit}Result`.
- O nome no banco é sempre citado como identificador; argumentos são parâmetros ligados.
- SQLite: novas sobrecargas públicas de `GoodbSqlite.CreateSessionFactory`/`CreateDataSource` com
  `Action<SqliteConnection>` para registrar as funções.
- Diagnósticos `ORM370` a `ORM375`, com um projeto de paridade para cada.
- Testes: conformidade nos dois bancos (incluindo injeção no nome), testes do gerador, uma chamada no smoke AOT.
- Gramáticas tree-sitter (goodbql e goml) e TextMate, cópia do highlight no Zed, commit fixado em `extension.toml`, guias.
- `INativeFunctionCatalog` e `NativeFunctionSignature`: **removidos** (não tinham usuário, e um catálogo lido em tempo de
  execução não tipa uma chamada que o build verifica).

## Decisões (a leitura mais conservadora de cada ponto em aberto)

- **Dois bancos:** `postgres::"…"` e `sqlite::"…"`, a mesma forma `database::coisa` da `038-database-prefix`, que foi lida
  antes. `DatabaseNames.cs` é idêntico ao daquela branch, para a integração não conflitar.
- Ou um nome sem banco, ou todos com banco, cada banco uma vez.
- `"schema.nome"` sem banco vale só para PostgreSQL (SQLite não tem schemas); `sqlite::"a.b"` é `ORM370`.
- Sem nome para o banco da sessão: a unit lança `NotSupportedException` antes de qualquer comando. O build não acusa.
- Partes do nome: no máximo 63 bytes (o PostgreSQL cortaria e chamaria outra função), no máximo um ponto, sem caracteres
  de controle.
- "Sombrear alias" foi lido nos dois sentidos: a declaração `alias` e o alias de linha, `let`, lambda e parâmetro
  (`ORM064` nestes).
- `scalar`, entidade ou coleção como resultado são recusados.
- Query sem `from` só seleciona chamadas de funções do banco (nem `std::now()`), sem parâmetro `optional` (`ORM375`).
- No PostgreSQL, todo argumento que não é parâmetro leva `CAST` para o tipo declarado, inclusive colunas: a coluna de uma
  tabela derivada pode ter tipo mais largo (houve `function goodb_small(integer) does not exist` em teste). Consequência:
  uma coluna `citext` declarada como `String` é convertida antes da chamada. Está no guia.
- Uma chamada não é aceita em `@check` nem `@default` (`ORM374`); a spec diz que também não é para `@policy`.
- **Mudança de comportamento:** `app::now()` antes era `ORM065`. Agora é chamada de função do módulo `app`: `ORM372` numa
  unit, `ORM374` numa definição. Os testes antigos foram atualizados.

## Comandos e resultados (sobre o conteúdo de `28bd88ae`)

| Comando | Resultado |
|---|---|
| `dotnet build Goodb.slnx -c Debug` e `-c Release` | 0 avisos, 0 erros |
| Core.Tests | 20/20 |
| FunctionalTests | 21/21 |
| Language.AotSmokeTests | exit 0 |
| Language.Tests | 722/722 |
| LanguageServer.Tests | 80/80 |
| Migrations.FunctionalTests | 53/53 |
| Migrations.Tests | 304/304 |
| Parity.Tests | 214/214 |
| Provider.PostgreSql.Tests | 15/15 |
| Providers.ConformanceTests | 1381/1381 |
| SourceGeneration.Tests (Release) | 3316/3316 |
| Spatial.PostgreSql.Tests | exit 0, 0 testes |
| `dotnet csharpier check .` | 1052 arquivos, sem diferença |
| `dotnet format Goodb.slnx --verify-no-changes --no-restore` | exit 0 (com o aviso de carga do workspace) |
| `dotnet publish` `linux-arm64` de Aot.SmokeTests, Language.AotSmokeTests e do language server | 0 avisos |
| Smoke AOT com `postgres:17-alpine` na porta 5432 | exit 0; `functions 3/13` nos dois bancos |
| Smoke do Language AOT e do language server | exit 0 |
| Benchmarks e Benchmarks.PostgreSql, job `dry` | exit 0 |
| `CI=1 ./validate-grammar.sh` (tree-sitter 0.25.10, `CC=cc`) | passou; a gramática não mudou depois |

## Revisores

- `architecture-reviewer`: 1ª rodada `REPROVADO` (`ORM371` divergia entre build e language server com arquivo quebrado);
  2ª `APROVADO COM RESSALVAS`.
- `backend-reviewer`: 1ª `REPROVADO` (dois bugs: `select { }` vazio gerava SQL inválido; coleção como argumento dava a
  mensagem de mutation; mais violações de regra); 2ª `REPROVADO` (uma linha em branco); 3ª `APROVADO`.

Ressalvas em aberto:
- A query sem `from` é marcada por alias vazio, sem modelo próprio.
- A lista `true/false/null/not` está repetida em `FunctionSyntax` e `UnitParser`.
- `DatabaseFunctionName.TryFrom` atribui `default` no retorno falso.
- `DatabaseNames` e `DatabaseEngine.All` enumeram os bancos separadamente; `SqlBlockHeader` tem literais próprios
  (anterior à feature).

## Prova de que os testes pegam

Desfiz e restaurei, em worktree separada, e o teste correspondente falhou: citação do nome, `CAST` em coluna, guarda de
banco sem nome, filtro de arquivo quebrado, ordem da primeira declaração, `select` vazio, coleção como argumento,
recuperação de declaração incompleta e posição do diagnóstico de `@default`.

Não fiz essa prova para a verificação de tipos dos argumentos, o registro da regra `ORM371` no gerador nem o gancho do
SQLite. Na primeira versão da feature, parte dos testes foi escrita junto com o código, não antes.

## Não verificado

- A extensão do Zed instalada num editor.
- O CI do GitHub e o publish AOT `linux-x64`.
- Funções sobre colunas com tipo diferente do declarado em banco existente (`citext` etc.).

## Para quem integra

- `origin/integration/night` avançou (17 commits, até `f8448b74`) enquanto a branch era feita. `git merge-tree` não mostrou
  conflito; não compilei nem testei a combinação.
- `tooling/zed-goodbql/extension.toml` fixa `75e043bf`, um commit desta branch. Se a integração reescrever o commit e a
  branch for apagada, o pino precisa ser atualizado.

## Defeitos encontrados fora da tarefa

1. **Stack overflow em Debug:** `dotnet run -c Debug --project tests/Goodb.SourceGeneration.Tests -- --treenode-filter
   "/*/*/NestingLimitTests/*"` termina com exit 134 também em `8a520aae`. Em Release passa.
2. **Módulo sem entidade:** com um módulo que só declara funções, `migration create` não grava nada para ele, e o teste
   `No_tables_differ_without_a_migration_from_each_schema_of_the_repository_to_each_other` acusa `lacks module …`. Nos
   testes, dei uma entidade ao segundo módulo (`routines_labels`). Falta decidir se o outline deve ignorar módulo sem
   tabela.
