# Observações das revisões de 036 e 038

Branch `fix/036-038-remarks`, criada de `origin/integration/night` em `102d3a2c`. Head `462903e4`, publicada. `main` continua em `102d3a2c`.

## Ler primeiro

1. **`integration/night` avançou durante o trabalho** (`33fe0db6`, 20 commits da 040). A branch **não** os contém e há **2 conflitos**. Testei o merge numa worktree descartável, sem commitar nada:
   - `GoodbGenerator.cs`: ficar com a linha da night (`EntityEmitter.Emit(@namespace, entity, targets, generatorConfig.Naming)`).
   - `UnitParser.cs`: ficar com a condição da night (`parameter.EntityTypeLocation is not null || TypeMap.TryMap(...)`), mantendo no `else` as duas linhas desta branch (`_leavesParametersOut = true;` e `_untyped.Add(parameter);`). Se escolher o bloco da night inteiro, ele precisa ter essas duas linhas.
   - Resolvido assim: build Release com 0 warnings; Language 843, SourceGeneration 3366 (3349 da night + 17 meus), Parity 221, Migrations 322, LanguageServer 101, todos passando. Os demais projetos não rodei na árvore mesclada.
2. **O item 2 contrariava um teste da 036.** `RepeatedEntityTests` esperava só `ORM013` quando a declaração que conta de `Chapter` não tem a referência `book`. Com o pedido ("exigir a referência `Owner` no modelo que conta"), passa a sair também `ORM026` para `position`. Segui o texto da tarefa e separei a expectativa no commit `fadda9b0`. Se o desejado era manter o silêncio, reverter `6e8d16c3` e `fadda9b0`.

## O que foi feito (um commit por item, na ordem 7, 5, 6, 8, 4, 3, 2, 1, 9)

| Item | Commit | Resultado |
|---|---|---|
| 7 | `322beb72` | `DeclaredEntity` de `ProjectEntities` virou `ProjectEntity` |
| 5 | `ba4dcc95` | `IsMigration` virou `IsMigrationOfEitherExtension` |
| 6 | `a8737351` | `ProjectCheck.Extension` no gerador; `ReferenceTargets` construído uma vez |
| 8 | `d1c35085` | `UnitParseResult.IsOfABrokenFile` |
| 4 | `da822370` | `IndentedBlock` soma as colunas; o `Aside` não se perde na quebra |
| 3 | `a62dd5c2`, `6bbd5075` | corte das anotações em `LineAnnotations.ReadFollowing` |
| 2 | `6e8d16c3`, `fadda9b0` | posição de lista só da declaração que conta |
| 1 | `f2995b7d`, `462903e4` | parâmetro de tipo desconhecido passa pelas regras que não leem o tipo |
| 9 | `63bb1de0` | textos em `ReplacementText`; `_leftOver` virou retorno |

Comecei pelo item 1 antes de reordenar; guardei em stash e commitei na ordem acima.

## Decisões

- **Item 3:** não dá para os dois parsers usarem a *mesma condição* sem mudar o que o usuário vê (testei: usar a do `UnitParser` nos dois acrescenta `ORM108`; usar a do `SchemaParser` move o erro do `;`). A leitura e a comparação de linhas agora ficam num lugar só, que devolve os dois resultados: de quem são as anotações e onde o `;` é procurado. Cada parser mantém o comportamento. Comparei diagnósticos do gerador e da biblioteca contra a base: 0 diferenças em 720 entradas quebradas e em outro conjunto focado em parênteses.
- A revisão levantou um caso incerto (`@nome` dentro de parênteses saltados, em outra linha). Era real: 50 linhas de diff na minha primeira versão. Corrigido em `6bbd5075`, com teste.
- **Item 1:** `ORM062/063/064/130` aparecem no build. `ORM061` só aparece pela biblioteca (language server), porque o gerador não julga unidades de arquivo com erro, para nenhum tipo. Também passam a valer para esses parâmetros as outras regras que não leem tipo (recusa de opcional em `select`, `order by`, query sem `from`; nome de parâmetro-lista usado como origem).
- **Item 1, limite que já existia:** em `(a: Int, a: Nope)` sai `ORM130`, e o erro "unknown parameter type" é descartado por vir depois do primeiro erro da unidade.
- **Item 9:** `SchemaParser` ficou com 1.034 linhas; a tarefa pedia tirar os textos, não mais que isso.

## Comandos e resultados (no head `462903e4`)

- `dotnet build Goodb.slnx -c Debug` e `-c Release`: 0 warnings, 0 erros.
- `dotnet run -c Release --no-build` por projeto, com `CC=cc`: Core 20, Functional 21, Language 816, LanguageServer 101, Migrations.Functional 53, Migrations 318, Parity 217, Provider.PostgreSql 15, Conformance 1500, SourceGeneration 3370: 0 falhas. `Language.AotSmokeTests` saiu 0. `Spatial.PostgreSql.Tests` tem 0 testes.
- Saem com código 1 sem argumentos: os dois projetos de benchmark (pedem `--filter`) e `Testing.PostgreSql` (é biblioteca). Os dois benchmarks com `--filter '*' --job dry`, como no CI, saíram 0 (rodados em `6bbd5075`).
- `dotnet csharpier check .` e `dotnet format --verify-no-changes`: limpos.
- AOT `linux-arm64`: `Goodb.Aot.SmokeTests`, `Goodb.Language.AotSmokeTests` e o language server publicados sem warning IL/AOT; os três executados com saída 0 (PostgreSQL `postgres:17-alpine`).
- Saída do gerador comparada byte a byte com a base: 565 arquivos, mesmos nomes e bytes (feito antes dos commits `6bbd5075` e `462903e4`, que só mexem em parsing de erro).

## Testes que falham sem a correção

Retirando o núcleo por um momento: item 1, 5 de 13 (SourceGeneration) e 2 de 8 (Language); item 2, 2 de 43; `Aside`, 1 de 1; posição do `;`, 2 de 2. Tudo restaurado.

## Revisores

- `backend-reviewer`: APROVADO (duas vezes; a segunda só sobre os dois últimos commits).
- `architecture-reviewer`: APROVADO COM RESSALVAS. Rodou antes de `6bbd5075` e `462903e4`.

Ressalvas que ficaram abertas:
- **Dono repetido** (por leitura, não executado): se só a declaração ignorada do *dono* tem a lista com `index:`, a posição ainda é aceita. Não mudei: o teste `..._when_the_owner_is_repeated_too` espera exatamente isso.
- `ParseParameters` preenche `_declared`/`_untyped` como efeito colateral; um tipo próprio seria mais claro.
- `DeclaredParameters` está repetido em `QueryModel` e `CommandModel`.

## Não verificado

- Nada em x64; o CI publica `linux-x64`.
- `tooling/grammar` não mudou e não foi validado.

## Defeitos fora da tarefa

- `Goodb.SourceGeneration.Tests` em **Debug** estoura a pilha em `NestingLimitTests` (`dotnet run -c Debug --project tests/Goodb.SourceGeneration.Tests`). Visto nesta branch; não conferi na base.
- `ChangeLine`: comentário ao lado cola no código quando este tem 21 colunas ou mais (`keep entity customers;// drop entity customers;`). Por leitura do `PadRight`; existia antes e não mudei, pois altera a saída.
- Depois de trocar de branch, `bin/` guarda pastas antigas de `Corpus` e o `Goodb.Parity.Tests` falha (vi 16 falhas em `ORM340`–`ORM361`); apagar `bin/obj` resolve.
- Ambiente: `TokenStyleTests` falha sem `CC=cc` (o `tree-sitter` procura `aarch64-linux-gnu-gcc`); falha igual na base.
