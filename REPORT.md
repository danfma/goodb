# 037: o que mudar nas coleções de valores antes de publicar pacotes

Branch `fix/037-before-packages`, a partir de `origin/main` `8a520aae`. Publicada até `69531063`.

## Para quem integrar

`git merge-tree` contra `origin/integration/night` aponta **um conflito**, em
`src/Goodb.Language/Ir/Dialects/SqlDialectRendererBase.cs`: a 042 acrescentou `RenderCall`/`RenderArgument` no mesmo
ponto em que esta branch acrescentou `LiteralFor`. São duas adições independentes: manter as duas. Não compilei nem
testei o resultado da integração.

## O que foi feito

1. **Ports do `Map`.** `IParameterWriter.WriteMap/WriteMapKey/WriteMapValue`, `IFieldReader.GetMap`, e
   `ICollectionReader.ReadArrayColumn/ReadMapColumn` para coleções dentro de coleções de entidades.
   `ValueCollectionJson` deixou de ser público: está em `src/StoredValues`, compilado como `internal` nos dois providers.
2. **Uma fonte para os formatos.** `StoredText` (mesma pasta) é usado pelo codec e pelo provider SQLite;
   `SqliteDateTimeText` foi removido. Os dois formatos de `Decimal` são diferentes de propósito e estão lado a lado.
3. **Default.** `ColumnSnapshot.Default` de coleção vazia é `'{}'`; o SQLite escreve `'[]'` pelo tipo da coluna.
4. **Duplicações.** `StoredSet.Distinct` substitui `UtcInstant.Distinct`, `StoredTime` e `WallClockDateTime.FromSet`;
   `WallClockDateTime.From(coleção)` substitui `FromElements`; o corte no microssegundo ficou só em `StoredPrecision`.
   `EditorBrowsable(Never)` no que só código gerado chama.
5. **Guia e spec 037** dizem que a ordem das entradas de um `Map` não é mantida.

## Bytes gravados

`ValueCollectionStoredFormConformanceTests` foi escrito e executado primeiro no código do `main` (PostgreSQL e SQLite),
com o conteúdo de todas as colunas fixado como literal. Depois acrescentei duas escritas de `prices`, e os valores novos
também foram gerados em um worktree do `main`. Na branch, os mesmos literais passam nos dois bancos, e as linhas
restauradas por SQL a partir deles são lidas como as escritas agora. Nenhum byte gravado mudou.

## Decisões

- **Literal `'{}'` em vez de marcador nomeado:** o contrato de `Default` já diz "como o PostgreSQL lê". Assim PostgreSQL,
  drift e baseline não precisam de caso especial; só os renderizadores SQLite, que já reescrevem literais.
- **Fontes vinculadas em vez de `InternalsVisibleTo` entre pacotes:** não cria acoplamento interno entre versões de pacotes.
- **Codec `internal`, não apenas escondido:** tornar público depois é possível; o contrário não. Um provider de terceiros
  teria de escrever o próprio codec.
- **`ReadArrayColumn/ReadMapColumn` em vez de decodificar um texto:** o contrato público não fixa como a coleção aninhada
  viaja (sugestão do revisor de arquitetura).
- **`FromStored(DateTime)` continua visível:** o código gerado e os providers o chamam, não só o gerado.
- **`DefaultExpression` não ganhou o tipo da coluna** (achado 4 da arquitetura): a interface é interna.

## Mudanças de comportamento

- **Corrigido no SQLite:** `hour in [x]` não encontrava a linha quando `x` tinha a 7ª casa decimal do segundo
  (`hour == x` encontrava; PostgreSQL encontrava). Teste em `MembershipConformanceTests`, visto falhar antes. A correção
  veio de usar um único formato de hora.
- **Artefatos de migração anteriores:** um artefato JSON gerado pelo `main` com coleção de valores guarda
  `empty_array()`, que os renderizadores novos já não traduzem. Não há release, então não criei compatibilidade. Não há
  artefato assim no repositório.

## Verificação

- `dotnet build Goodb.slnx -c Debug` e `-c Release`: 0 avisos, 0 erros.
- `dotnet run -c Release --no-build` por projeto, rodando sozinho, antes do último commit (só comentários; depois dele
  refiz builds e formatação):
  Core 24, Functional 21, Language 722, LanguageServer 80, Migrations.Functional 53, Migrations 311, Parity 207,
  Provider.PostgreSql 15, Conformance 1381, SourceGeneration 3267: 0 falhas. `Language.AotSmokeTests` saiu com código 0.
  `Spatial.PostgreSql.Tests` roda 0 testes.
- `dotnet csharpier check .` e `dotnet format Goodb.slnx --verify-no-changes --no-restore`: sem apontamentos.
- `dotnet publish tests/Goodb.Aot.SmokeTests -r linux-arm64 -c Release`: sem aviso de trimming/AOT; executado contra
  `postgres:17-alpine` na porta 5432 com o `DATABASE_URL` do CI: código 0.

### Mutações (desfiz o núcleo e vi os testes falharem)

Codec público de novo; hora sem corte no texto compartilhado; `Uuid` em minúsculas; `'{}'` para array no SQLite (gerador
e migrations, separadamente); marcador antigo; `Set` sem distinct; atributo removido; `GetMap` vazio nos dois providers.

Na primeira rodada, `GetMap` vazio **passou**: o teste das linhas restauradas comparava duas leituras do mesmo código.
Reforcei o teste (leitura pela entidade contra leitura aninhada) e a mutação passou a falhar. As mudanças posteriores às
revisões (`ReadArrayColumn/ReadMapColumn`, atributo na classe `StoredSet`) não tiveram mutação própria.

## Revisores

- **backend-reviewer:** APROVADO. Três achados menores, aplicados. Na execução completa dele, 16 de 5254 testes falharam,
  com os revisores e as minhas execuções disputando a máquina (os que ele leu eram timeouts). Na execução isolada final,
  nenhum falhou.
- **architecture-reviewer:** APROVADO COM RESSALVAS; após as correções, APROVADO na reconferência, com duas ressalvas de
  comentário, aplicadas. Ele relatou que a suíte do gerador não roda inteira no ambiente dele (`NestingLimitTests` com
  stack overflow, também no `origin/main`). Nas minhas execuções em Release ela passou inteira; não investiguei.

## Não verificado

- O CI do GitHub e `linux-x64`.
- Os publishes AOT de `Language.AotSmokeTests` e do language server, e os benchmarks.
- A integração com `integration/night`.
- O efeito dos `EditorBrowsable` em uma IDE, a partir de um pacote.
- Um provider de terceiros implementando as interfaces novas.

## Fora da tarefa

- O possível stack overflow de `NestingLimitTests` acima (relato do revisor; não reproduzi).
