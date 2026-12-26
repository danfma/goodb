# `database::thing`: uma regra para o que existe em um banco só

Branch `038-database-prefix`, criada a partir da ponta de `038-annotations-after-2` (`cd872917`). Ponta: `b0f51d95`, publicada. Sem PR, sem merge, sem force-push, sem commits de merge.

## Atenção: o `main` mudou durante a tarefa

No início, o `origin/main` (`f07709f2`) não continha o trabalho de anotações após o tipo, por isso parti da branch. Agora o `origin/main` (`8a520aae`) contém esse trabalho, e há 44 commits dele que não estão nesta branch. **Não os trouxe.**

Ensaio em uma worktree descartável (aplicar o diff desta branch sobre `8a520aae`):
- Conflito em `src/Goodb.Language/Parsing/Annotations/AnnotationReader.cs` e em `tooling/zed-goodbql/extension.toml`.
- O `main` tem arquivos novos com a forma antiga `sql(postgres)` (`Chains/ChainPerson.cs`, `MigrationCommandConformanceTests.cs`, `MigrationStepConformanceTests.cs`). O conversor deve ser rodado sobre eles ao integrar.
- Não compilei nem testei a combinação.

## O que foi feito

- **Blocos SQL:** `postgres::sql { … }` e `sqlite::sql { … }`. `sql { … }` continua valendo para todos os bancos. `sql(…)` é `ORM105` com o texto novo (`sql(postgres, sqlite)` vira `sql`), um erro só. Nenhuma palavra é reservada, com teste para entidade, módulo e membro.
- **Anotações:** `@database::name(…)` é lido em esquemas e migrações. O catálogo diz quem aceita prefixo (`TakesDatabase`); hoje nenhuma aceita. A anotação conhecida é lida como se não tivesse prefixo, para não gerar erro em cascata.
- **Diagnósticos:** `ORM380` (banco desconhecido), `ORM381` (anotação não aceita prefixo), `ORM382` (anotação desconhecida com prefixo, lista todas). `ORM383` e `ORM384` ficaram livres.
- **Conversor:** reescreve os cabeçalhos em `.goml`, Markdown e strings C#, e não toca nos corpos SQL.
- **Gramáticas:** tree-sitter (inclusive o scanner externo), TextMate, cópias do Zed, pin do Zed em `756d4155`, testes de corpus, highlight e escopos.
- **Texto:** specs 028 e 031, guias, `CONTRIBUTING`, `editor-integration`, e o comentário que o `create` escreve sobre o `todo`.

## Decisões

1. **`mysql::sql` não é cabeçalho de bloco**, seguindo à letra "só `sql` logo após `postgres::` ou `sqlite::` conta". Custo medido: `mysql::sql { SELECT $$ } $$; }` dá `ORM380` **e** um `ORM230` espúrio (`found '$'`). Se quiser um erro só, o lexer pode ler o corpo de qualquer `x::sql`, como fazia com `sql(mysql)`.
2. Na forma antiga, o lexer ainda pula o corpo (para o erro ser único), mas o parser descarta o bloco.
3. Os nomes dos bancos viraram um value object, `DatabaseName`. `Annotation.Database` ainda não tem consumidor: a feature 041 (`policy`) precisa lê-lo quando marcar `TakesDatabase`.
4. **SQL injetado:** tree-sitter e Zed usam `sql` para todos, porque não há gramática por banco compartilhada entre editores. No TextMate, o corpo ganha `meta.dialect.postgres` ou `meta.dialect.sqlite`.
5. No tree-sitter e no TextMate, a forma antiga passa a ser erro ou fica sem highlight de SQL.
6. O conversor deixa com uma nota uma lista que contém comentário.
7. **Locks:** não há `migrations.lock` versionado no repositório, então não houve o que reescrever. Quem converter as próprias migrações precisa rodar `goodb migration lock`.

## Comandos e resultados (ponta `b0f51d95`)

| Comando | Resultado |
| --- | --- |
| `dotnet build Goodb.slnx -c Debug` e `-c Release` | 0 avisos, 0 erros |
| `dotnet run -c Release --no-build --project tests/<nome>` | Core 20, Functional 21, Language 753, Migrations.Functional 53, Migrations 294, Parity 210, Provider.PostgreSql 15, Conformance 1292, SourceGeneration 3283: 0 falhas. Spatial tem 0 testes. Language.AotSmokeTests saiu com código 0 |
| `dotnet csharpier check .` | ok (927 arquivos) |
| `dotnet format Goodb.slnx --verify-no-changes --no-restore` | código 0 |
| `tooling/grammar/validate-grammar.sh` (tree-sitter 0.25.10, `CC=clang`) | passou; 0 divergências entre tree-sitter e TextMate |
| `dotnet publish … -r linux-arm64 -c Release` (os dois projetos AOT) | sem avisos IL/AOT/trim |
| `Goodb.Aot.SmokeTests` publicado, com `postgres:17-alpine` e o `DATABASE_URL` do CI | código 0 |

Durante o gate houve falhas reais, causadas por mim: uma linha com anotação prefixada em um fixture de highlight que os testes leem como esquema válido (1 falha em Language, 3 em Conformance). Recoloquei a linha para confirmar que as 3 vinham dela, e removi.

Nenhum `.verified` mudou.

## Revisores

- **`backend-reviewer`:** primeiro `REPROVADO`. O principal era uma regressão: o conversor tomava `extending sql {` por bloco SQL e deixava a entidade sem converter. Corrigido com teste; segunda passada `APROVADO`, sem achados.
- **`architecture-reviewer`:** `APROVADO` com ressalvas. Continuam abertas:
  - o conversor é a terceira implementação das regras léxicas de SQL (depois do compilador e do `scanner.c`), e o reconhecimento de cabeçalho não tem casos compartilhados;
  - quando uma anotação passar a aceitar prefixo, os consumidores precisam ler `Database`, senão ela valerá para os dois bancos sem aviso.
- Os commits feitos depois da segunda revisão são só de testes e não foram revisados.

## Desfazer cada correção

Em worktree descartável ou restaurando em seguida, desfiz o núcleo de cada uma e os testes falharam: cabeçalho `database::sql` (22), forma antiga (10), `;` ausente (2), leitura do prefixo em anotação (22), recusa do prefixo (18), `remove @table` (2), comentário do `create` (4), no conversor a reescrita (10), corpo intocado (3), `extending` (2), número antes de `$$` (1) e string `E'…'` (1), o scanner do tree-sitter e as regras TextMate de anotação e de `sql`.

O corpo intocado não tinha teste que falhasse; escrevi um depois de ver isso.

## Não verificado

- Nenhum editor foi aberto, e a extensão do Zed não foi construída.
- O CI não rodou. Publiquei em `linux-arm64`, não `linux-x64`.
- Os benchmarks não foram executados.
- "Byte a byte" para esquemas sem prefixo se apoia nos snapshots e testes existentes; não comparei a saída antes e depois em separado.

## Defeitos fora da tarefa

- A spec 031 diz que o `apply` avisa `… block at line 3 skipped on SQLite`, mas não há essa mensagem em `src` (`grep -rn 'skipped on' src` não retorna nada). Achado pelo `architecture-reviewer`.
