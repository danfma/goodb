# Motor de migrações em ordem antes do SQLite

Branch `fix/031-engine-order`, criada sobre `031-g2-on-create` (`0bd5cb23`), que o `origin/main` ainda não contém. Enviada ao remoto, head `0f46e196`, sem merge commits, sem PR.

## O que foi feito (os oito itens; nenhum já estava resolvido)

1. **Regra quadrática** (`3a11f0be`): a regra do schema do histórico julga só o que cada instrução colocou em algum lugar. O teste mede a alocação de 500 instruções `alter` sobre 500 e sobre 4.000 entidades. Antes: 6,6 MB contra 23 MB. Agora passa (razão abaixo de 1,5).
2. **Uma entrada só** (`19d1dd9d`): `MigrationReplay.Run` aplica a regra; o record `Replaying` saiu. Fiz este item antes do 1.
3. **Alvo de referência** (`252e4735`, `c9b74773`): `SchemaState.Targets` leva o nome qualificado. Havia um defeito real: entre duas mudanças de módulo, a tradução gerava a chave estrangeira para outra entidade de mesmo nome (o teste recebia `a.client` em vez de `b.client`).
4. **Portas em `Applying`** (`ca14c27b` e os commits de revisão): `IMigrationDatabase`, `IRunLock`, `IHistoryRecords`, `IStatementExecution`, `IScriptText`, `IChangeWriter`, com as implementações em `Applying/PostgreSql`. Nenhum código de SQLite.
5. **Escrito duas vezes** (`8185065e`): nomes de tabela mantida decididos em `RelationNames`; a recusa do schema do histórico saiu de `MigrationRefusal` para `HistorySchema`; a chave do lock é um fonte só (`src/Shared/PostgreSql/SchemaLockKey.cs`) compilado nos dois assemblies; dois textos repetidos.
6. **Pequenos** (`809a6b86`): `Schemas` abstrato; bindings só de leitura por fora; `UnansweredCommit`; `CatalogLookups` virou `ConstraintCatalog` e `PostgreSqlText`; `InternalsVisibleTo` para `Goodb.Tool` removido de `Goodb.Language` (não era necessário); nomes do `plan.md`.
7. **Texto** (`4d1cb938`): as duas recusas de lock perdido e o guard do script citam o pooler em modo transaction.
8. **`RollbackAsync`** (`3fd5ae04`): reproduzido com `pg_terminate_backend`; com a conexão já caída, não lança mais, e a primeira falha é a vista. Se o rollback for o primeiro a encontrar a conexão caída, continua lançando `DbException` (há teste).

## Mudanças de comportamento além do texto

Pedidas pelos itens, mas vale declarar no PR:
- o `RollbackAsync` do provider (item 8) afeta qualquer usuário do provider;
- a chave estrangeira entre duas mudanças de módulo agora aponta para a entidade certa (item 3).

## Decisões

- A chave do lock vai por arquivo compartilhado, para não criar API pública no kernel.
- Em `RelationNames`, o `Replay` entrega as constraints mantidas. Mover os helpers para `Schema` inverteria a dependência.
- A recusa do schema do histórico continua em dois lugares (replay com o nome padrão; apply com o nome configurado), agora com o texto comum compartilhado. Unificar de fato mudaria mensagens.
- `PostgreSqlTableLookup` (`baseline`) e a tradução ficaram como estavam: estão fora de `Applying`. O `plan.md` ganhou a seção "What piece I still meets".
- Sem SQL novo de banco, portanto sem prova nova em SQLite.

## Comandos e resultados (no head final)

- `dotnet build Goodb.slnx` Debug e Release: 0 avisos, 0 erros.
- `dotnet csharpier check .`: 935 arquivos, ok. `dotnet format --verify-no-changes`: exit 0, com o aviso "Warnings were encountered while loading the workspace".
- Testes (`dotnet run -c Release --no-build`), 0 falhas: ConformanceTests 1309 (11m28s), SourceGeneration 3030, Language 664, Migrations 290, Parity 149, Migrations.Functional 53, FunctionalTests 21, Core 20, Provider.PostgreSql 15; Language.AotSmokeTests exit 0; Spatial.PostgreSql tem 0 testes.
- `Goodb.Testing.PostgreSql` é biblioteca; não roda.
- Benchmarks: `--filter '*' --job dry` nos dois, exit 0. Rodados depois do item 8, antes dos commits de revisão.
- AOT `linux-arm64`: `Goodb.Aot.SmokeTests` publicado sem aviso IL/AOT e executado com `postgres:17-alpine` na 5432 e a `DATABASE_URL` do `ci.yml`, exit 0. `Goodb.Language.AotSmokeTests` também publicado sem aviso e executado, exit 0. O `ci.yml` usa `postgres:latest`; segui a instrução (17-alpine).

## Desfazendo o núcleo de cada correção

Feito num worktree separado, antes dos commits de revisão:
- item 2 (sem a chamada no replay): 8 de 9 testes falham;
- item 1 (lendo o schema inteiro a cada instrução): o teste de alocação falha (24,8 MB), os outros 8 passam;
- item 3 (ignorando o binding): `BetweenMovesTests` falha;
- item 7 (outro texto): 3 testes falham;
- item 8 (sem a checagem do estado): 1 de 2 falha.

A primeira tentativa de mutação do item 1 não compilou (analisador) e foi refeita; o resultado acima é o da segunda, no head final. Os itens 4, 5 e 6 são refatorações sem teste próprio.

## Revisores

- **architecture-reviewer:** APROVADO COM RESSALVAS (antes dos commits de revisão; não rodei de novo). Corrigido: escritor de SQL injetado na tradução, nome da preparação de sessão, pontos do SQLite no `plan.md`.
- **backend-reviewer:** REPROVADO, REPROVADO, depois APROVADO. A última sugestão (um comentário) foi aplicada depois do veredito.

Ressalvas abertas, para a peça I:
- as portas não comportam o SQLite da spec como estão (SQL escrito antes de abrir o banco, sem reconstrução de tabela nem `foreign_key_check`);
- não está definido o que substitui o lock no SQLite;
- `ORM244` depende de `SqlState`, e `HistorySchema` carrega regras de nome do PostgreSQL;
- `IStatementExecution` mistura executar e interpretar falhas;
- `HistoryOf` só confere o dialeto depois de pedir o lock (já era assim);
- `IMigrationDatabase.Changes` só é usado por testes: em `src` ainda não há quem componha o motor novo (a CLI usa o motor JSON).

## Integração com o main

O `origin/main` (`8a520aae`) está 86 commits à frente da base comum `ea8b83af` e não foi trazido. Um `git merge-tree` de teste dá 41 conflitos com esta branch; a própria `031-g2-on-create` já dá 27. Os 038/039 mudaram sintaxe e motor, então a integração pede uma tarefa própria.

## Não verificado

- CI no GitHub (nada de PR).
- Pooler real em modo transaction: o texto do item 7 não foi testado contra um.
- `linux-x64`.

## Defeito fora da tarefa

**`PostgreSqlSession.CommitAsync` esconde a primeira falha do mesmo jeito.** Reprodução: `BeginAsync`; `pg_terminate_backend` do processo da sessão; `ExecuteAsync("SELECT 1")` falha com `DbException`; `CommitAsync()` lança `ObjectDisposedException: NpgsqlTransaction` (com o `57P01` como causa interna). Rodei como teste temporário e removi. Não corrigi: o item 8 fala do rollback, e um commit que não lança teria de ser pensado com cuidado, porque terminar sem erro significa que algo foi gravado.
