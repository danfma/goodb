# 031: a tradução das migrations deixa de conhecer o PostgreSQL

**Branch com o resultado:** `fix/031-translation-ports`, enviada em `920f0ecc`, sobre `origin/main` `8a520aae`
(que já contém `bb0181e0`, "keep a constraint that is removed by its name and said again").
`fix/031-engine-order` não foi alterada. Nada foi enviado para `main` e nenhum PR foi aberto.

Commits sobre `main`, depois dos trazidos da `engine-order`:

- `8e02e4fc`: trabalho da `engine-order` sobre `main`, convertido para a sintaxe nova (anotações depois do tipo, `.goml`).
- `a2be7176`: o refactor (itens 1 a 10).
- `61d6de22`: correções das revisões.
- `920f0ecc`: cadeias aleatórias.

## O que foi feito

1. A tabela física é neutra. Cada banco diz o que mantém (`IDatabaseTranslation.ConstraintsKept`).
2. `CreateTable` aceita chaves estrangeiras. O PostgreSQL continua criando-as depois.
3. `TranslatedMigration` tem unidades com as tabelas antes e depois.
4. Nomes de índice, nomes temporários, `ALTER SCHEMA` e a escrita de `ALTER` estão em `Translation/PostgreSql`.
5. Leitura (`ReadableDirectory`) separada de preparação para um banco (`PreparedDirectory`).
6. Porta `ITableLookup`; a regra do histórico é `HistoryAgreement`.
7. Um só predicado (`DiagnosticInfo.IsErrorBesidesTodo`); `Identities` e `Id` são parâmetros do construtor.
8. `MigrationProposal`, só leitura, usada por `create` e `status`. `MigrationSequence` deixou de ser `IMigrationSource`.
9. `plan.md` atualizado.
10. `Translate` e a busca de tabelas foram divididos.
11. As cadeias sorteiam coleções de valores, `Decimal`, `DateTime` e `@unique` em referência.

Nenhum código de SQLite foi escrito.

## Achado importante

Desde a 038, o `RandomSchema` escrevia anotações antes do nome do membro (e do módulo), forma que foi removida. Os
dois testes aleatórios descartavam em silêncio todo schema com membro anotado, então testavam bem menos do que
parecia. Corrigido, com o teste `A_random_schema_writes_no_removed_form`.

Com isso, as cadeias passaram a falhar (21 de 400 na primeira rodada). Todas as falhas que investiguei eram da pessoa
simulada ou dos geradores de valores, não do engine:

- valores inteiros em coluna `timestamptz`;
- literal de referência sem nenhuma linha correspondente (chave que mudou de tipo, ou entidade recém-criada);
- preenchimento que quebrava um `check(a != b)`.

Não encontrei defeito de engine.

## Decisões

- **`status` com `todo` ou projeto com erro:** não calcula drift e diz por quê (`ProjectProblems`), porque `create`
  também não escreveria. Antes, com `todo`, o drift aparecia. Mudei a asserção do teste
  `Status_reads_a_directory_with_a_todo_...`.
- **`status --check`:** a spec agora diz que também falha quando o drift não pôde ser olhado. A linha de comando ainda
  não existe.
- **Cadeia sem linha para referenciar:** quando a referência obrigatória aponta para uma entidade criada na própria
  migration, a cadeia termina como uma recusa avisada.
- **`declare`:** é uma única unidade traduzida, das tabelas anteriores às posteriores.
- **Value objects para id de entidade e nome de membro:** não criados; não simplificavam os itens 1 a 5.
- **Diferença de comportamento:** `DatabaseOrder` e `HistorySchemaRule` contavam qualquer diagnóstico que não fosse
  `todo`, inclusive avisos. Agora contam só erros.
- **Assinaturas internas:** `MigrationStatusReader.ReadAsync` recebe os arquivos do projeto (`SchemaSource`).

## Comandos e resultados (no conteúdo de `920f0ecc`)

| Verificação | Resultado |
|---|---|
| `dotnet build Goodb.slnx` Debug e Release | 0 warnings, 0 erros |
| `dotnet csharpier check .` | 1066 arquivos, sem pendências |
| `dotnet format Goodb.slnx --verify-no-changes --no-restore` | código 0 (com o aviso de carga do workspace) |
| Core / Functional | 20/20, 21/21 |
| Language / LanguageServer / Language.AotSmoke (via `dotnet run`) | 731/731, 80/80, código 0 |
| Migrations / Migrations.Functional | 317/317, 53/53 |
| Parity / Provider.PostgreSql / SourceGeneration | 207/207, 15/15, 3266/3266 |
| Providers.Conformance (inclui as 400 cadeias) | 1376/1376 |
| Spatial.PostgreSql.Tests | 0 testes no projeto, código 0 |
| Benchmarks e Benchmarks.PostgreSql (`--job dry`) | código 0 |
| Cadeias, 2000 a partir da seed 30000000 | 0 falhas; 5480 migrations aplicadas; 57 terminadas em recusa avisada |
| AOT `Goodb.Aot.SmokeTests` linux-arm64 | publicou sem warnings; rodou contra `postgres:17-alpine`, código 0 |

**SQL do PostgreSQL idêntico:** gravei, com instrumentação temporária (não commitada), todo o SQL preparado pela suíte
de conformidade antes do refactor e com o código final rodando os testes de `a2be7176`: 13457 blocos antes, 13491
depois, 1814 distintos nos dois, nenhum perdido e nenhum novo (ignorando ids aleatórios de role). Os blocos a mais são
repetições, de testes acrescentados. O único bloco de `Goodb.Migrations.Tests` não tem par, porque ler um diretório
já não gera SQL.

## Testes falham sem a correção

Desfiz o núcleo de cada correção, vi a falha e restaurei: tabela neutra (item 1), chaves na criação (2), estados do
`declare` (3), predicado de erro (7), drift nas condições de `create` (8) e sequência como fonte de `apply` (8). Os
itens 4, 5, 6, 9 e 10 são movimentos de estrutura, sem teste próprio de comportamento. No item 11, as falhas foram
vistas antes de cada correção.

## Revisões

- `backend-reviewer`: **APROVADO (com ressalvas)**, sem bloqueantes.
- `architecture-reviewer`: **APROVADO COM RESSALVAS**, sem bloqueantes.

Apliquei a maior parte das ressalvas. **Não rodei os revisores de novo** depois dessas correções e das últimas
mudanças nas cadeias.

Ressalvas em aberto, para quando vier a peça I (SQLite):

- `MigrationApplier` e `MigrationScript` recebem o banco e, à parte, uma fonte já preparada para um banco; nada
  garante que sejam o mesmo.
- A comparação de `Authoring/Comparison` ainda escreve checks e defaults como o PostgreSQL (anotado no `plan.md`).
- `DerivedNames.Between` e `Kept` hoje só são usados por testes, e a regra "chave ou `unique` é índice" está em dois lugares.
- `FoldedConstraints.KeptByPostgreSql` continua na biblioteca da linguagem.
- O texto de `DropStated` cita a tabela como `"schema"."tabela"`, o que ficará impreciso no SQLite.

## Não verificado

- Nada roda no SQLite pelas portas novas, pois não há adaptador.
- CI do GitHub não foi observado; o AOT foi só linux-arm64 (o CI usa linux-x64).

## Ambiente

`/tmp` estava com 94% de uso. Removi duas cópias antigas do repositório em `/tmp` e quatro containers
`postgres:16-alpine` que nunca tinham iniciado. Containers que já estavam rodando ficaram como estavam.
