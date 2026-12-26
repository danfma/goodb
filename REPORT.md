# 031-H: os comandos usam o novo motor de migrações

Branch `031-h-commands`, a partir de `d1d14bdd` (`031-i-sqlite`). Último commit: `e0e0ac55`, enviado.

## Atenção na integração

`origin/integration/night` avançou (`33fe0db6`, com a feature 040) e não está nesta branch. `git merge-tree` acusa:

- conteúdo em `docs/guides/goodbql-schema.md`;
- modificado lá e removido aqui: `MigrationDdlRendererBase.cs`, `MigrationStatement.cs`, `MigrationRunner.cs`, `SchemaDiffer.cs`.
  As mudanças de lá nesses quatro arquivos adaptam o motor JSON a chaves estrangeiras de várias colunas
  (inclusive a consulta de linhas órfãs da mensagem de erro);
- `tests/Goodb.Providers.ConformanceTests/CompositeReferenceMigrationConformanceTests.cs` usa `MigrationRunner`
  (`Create`, `ApplyAsync`, `BaselineAsync`), que aqui não existe. O teste precisa ser portado para o motor novo.
  Não portei nem verifiquei se o motor novo cobre tudo o que esse teste cobre.

Os demais commits de lá vindos de `031-i` (até `7098e9a9`) foram testados juntos antes: merge sem conflito sobre
`49e075f7`, build sem avisos e testes de conformidade `Sqlite*` 203/0. Isso não inclui a 040.

## O que foi feito

- `goodb migration create` (`--name`, `--empty`), `apply`, `status` (`--check`), `script` (`--provider`, `--from`,
  `--to`), `rebase` (`--onto`), `lock`, `baseline` (`--through`) e `mark` (`--applied`, `--forget`) sobre `.goml`,
  em PostgreSQL e SQLite. `dry-run` removido. ConsoleAppFramework mantido.
- Motor JSON removido com os testes dele, depois de o motor novo cobrir o que eles provavam.
- Os itens "known before starting" da tarefa foram atendidos (fachada por `InternalsVisibleTo`, um apresentador de
  diagnósticos, origem do lock de outra branch, rebase interrompido, porta assíncrona, `Onto(BranchLock)`, `--onto`
  inválido, `create` com o que não pôde escrever, intervalo de `script` na recusa do `mark`, código 1 para uso errado).
- Guias, spec e plano reescritos ou atualizados. Stories 1, 2 e 4 com a ferramenta real em PostgreSQL e SQLite;
  story 3 com um repositório Git real.

## Decisões (leitura conservadora)

- `script --provider` é obrigatório.
- Acrescentei `--history-schema`. O `mark` recebe a migração antes das opções.
- `create` avisa quando a pasta só tem artefatos JSON; um assembly compilado por versão anterior é recusado.
- Cancelamento sai com 130.
- **Quebra:** convenções de nomes misturadas agora são `ORM234` (a ferramenta antiga aceitava).
- As operações públicas do motor antigo e `QualifiedTableName` foram removidas (a linha H as substitui por
  `DatabaseChange`); a spec registra isso.
- `rebase --move` mantido.
- `status` não cria arquivo SQLite. De um caminho que não existe, avisa e mostra tudo pendente. De uma URI `file:`
  ou `|DataDirectory|` que não existe, falha com o erro do SQLite, porque a ferramenta não sabe qual arquivo elas
  nomeiam. Arquivo existente que não pode ser aberto (ou em diretório sem permissão) também falha.

## Verificações

No commit final `e0e0ac55`:

- `dotnet build Goodb.slnx -c Debug` e `-c Release`: 0 avisos, 0 erros.
- `Goodb.Migrations.FunctionalTests`: 79/0.
- `bash tooling/packaging/verify.sh`: passou (`linux-arm64`, `0.1.0-preview.1`).
- `Goodb.Aot.SmokeTests` publicado para `linux-arm64` sem avisos de trimming/AOT e executado com `postgres:17-alpine`
  na porta 5432: saída 0.
- `dotnet csharpier check .` e `dotnet format Goodb.slnx --verify-no-changes --no-restore`: passaram.

Os demais projetos rodaram em código equivalente a `49e075f7`; depois disso só mudaram `Goodb.Tool`, um arquivo de
testes funcionais e um guia: Core 20/0, FunctionalTests 21/0, Language.Tests 808/0, LanguageServer 101/0,
Migrations.Tests 225/0, Parity 217/0, Provider.PostgreSql 15/0, SourceGeneration 3332/0,
Providers.ConformanceTests 1420/0, Language.AotSmokeTests saída 0, Spatial sem testes (saída 0).

Uma execução da suíte funcional estourou o limite de 400 s que eu havia posto (código 124); repetida sem limite
curto, passou em 6m43s.

## Revisões

- `architecture-reviewer`: APROVADO. Ficou aberto: o `CLAUDE.md` ainda descreve a feature 014 como ativa (não
  alterei); `MigrationRecorder` monta uma linha de comando da CLI.
- `backend-reviewer`: aprovou o código principal (em `49e075f7`) depois de duas reprovações. A correção do `status`
  foi reprovada quatro vezes (criação de arquivo, URI, `|DataDirectory|`, diretório sem permissão) e aprovada em
  `e0e0ac55`. Observações abertas: a troca textual de `mode=rwc` por `mode=rw` atingiria um nome de arquivo com esse
  trecho; `-c "Data Source="` termina com uma mensagem interna pouco clara (sem criar arquivo).

## Testes de mutação

Desfiz o núcleo de dez correções e os testes falharam: origem do lock, rebase interrompido, `create` com o
indecidido, intervalo do `mark`, `--onto` inválido, guarda de argumento do `mark`, aviso de JSON, recusa de build
anterior, `--history-schema`, saída 130. Nas correções do `status` vi os testes falharem antes da correção, exceto o
do diretório sem permissão, escrito junto com ela.

## Não verificado

- CI real e `linux-x64`.
- Cancelamento do processo Git ao ler o lock de outra branch (sem teste de mutação).
- `status` em SQLite com WAL em mídia somente leitura.
- O roteiro do guia foi percorrido com clone local e outra porta de PostgreSQL, não com clone do GitHub.

## Fora da tarefa

- Listar `migrations/migrations.lock` como `AdditionalFiles` antes de ele existir quebra o primeiro build (CS2001 e
  `ORM234`). O guia manda importar o `.targets`, e a spec anota.
- `CLAUDE.md` desatualizado quanto à feature ativa.
