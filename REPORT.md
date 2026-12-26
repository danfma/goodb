# Feature 040: referências a uma entidade com chave composta

**Branch com o resultado: `040-composite-references`** (GitHub `danfma/goodb`), head `53b99b8b`, enviada.
Não abri PR, não fiz merge e não toquei em outra branch.

A branch está sobre `origin/main` `8a520aae`. Além da 040, ela leva os 10 commits da `038-database-prefix` que o
`main` ainda não tem: fazer merge da 040 leva esses commits junto.

## O que foi feito

- **Spec:** `specs/040-composite-references/spec.md`.
- **Referência:** `slot: Slot` vira uma coluna por parte da chave (`slot_row`, `slot_column`), com uma única foreign key.
  Funciona com parte que é ela mesma referência, em qualquer profundidade. A opcional ganha um `check` "todas nulas ou
  nenhuma". O mapeamento é uma lista de pares (coluna, coluna referida).
- **Consultas e comandos:** atribuição, `==`/`!=`, leitura de parte sem join, join em todas as colunas, shapes,
  `[left] join`, `let`, `order by`, `with`, `upsert`, `@unique`/`@primary` sobre a referência, coleções, `index:`.
- **Parâmetro que é chave:** `seat: Seat` vira `SeatKey` no C#. `optional Seat` só em queries. Lista de chaves é recusada.
- **C#:** uma propriedade por coluna, igualdade por todas as partes, `readonly record struct <E>Key`, `GetAsync` por ela.
- **Migrations:** replay, `create`, `keep`/`restore`, snapshot, lowering físico e `baseline`.
- **Docs:** `docs/guides/goodbql-schema.md` e `queries-and-mutations.md`.
- **Gramática:** sem mudança, porque não há sintaxe nova.
- **Diagnósticos:** `ORM165` (só o que ainda não dá para guardar), `ORM340` (ciclo de chave), `ORM341` (`@column` em
  referência de várias colunas), `ORM342` (várias colunas onde se espera um valor), `ORM343` (entidade com o nome do
  tipo de chave de outra). Colisão de colunas continua `ORM013`.

Commits da 040, do mais antigo para o mais novo: `84f9dc46` (spec), `da0499df` (conversão dos blocos `sql` que o `main`
trouxe), `314dc548` (núcleo), `1cefc51b` (migrations), `b2316066`, `6b8d3933`, `82fe2667` e `56388f68` (correções das
revisões), `9cacebb1` (AOT), e dois de testes até `53b99b8b`.

## Decisões que tomei, e por quê

1. **"Byte a byte" contra o item 4.** Uma entidade com `@primary(a, b)` que **ninguém referencia** agora gera C#
   diferente (struct da chave, `Equals`/`GetHashCode`), porque o item 4 pede isso para a entidade. A garantia de saída
   idêntica vale para schemas sem chave composta. Nenhum arquivo `.verified` mudou.
   **Se você quer a saída antiga para essas entidades, isto precisa mudar.**
2. **`order:` e `key:` por uma referência são recusados** (`ORM176`/`ORM178`), como já eram para referência simples. Para
   chave composta, essas formas significam dono composto, ou elemento com referência composta na chave.
3. **`overwrite`** nunca preenche parte de chave: `ORM155` a `ORM157` proíbem `@generated`, `@default` e `@concurrency`
   em chave composta. O teste cobre um `insert` com `overwrite` que também grava uma referência composta.
4. **Comparar referência de chave simples continua recusado** (`t.writer.id` é o que se compara). Não alarguei a tarefa.
5. **Colunas guardadas com `keep` não acompanham o rename de uma parte da chave.** A recusa é não destrutiva e a mensagem
   manda restaurar com o nome antigo.
6. **Preencher referência composta com `= valor` em migration é recusado** (`ORM342`). Trocar as colunas de um membro que
   permanece pede `declare`.
7. **`ORM343`** é um diagnóstico que a tarefa não pedia, dentro da faixa 340–349.
8. **Granularidade dos commits:** não há um commit por item. Referência, uso, coleções e C# estavam entrelaçados e
   saíram num commit de núcleo. **Nem tudo foi estritamente test-first**: os testes de `order:`/`key:`/`overwrite`, por
   exemplo, são de cobertura e passaram na primeira execução.

## Comandos e resultados (sobre `53b99b8b`)

| Comando | Resultado |
| --- | --- |
| `dotnet build Goodb.slnx` Debug e Release | 0 warnings, 0 erros |
| `Goodb.Providers.ConformanceTests` | 1399/1399 (antes da feature: 1373/1373) |
| `Goodb.SourceGeneration.Tests` | 3276/3276 |
| `Goodb.Language.Tests` | 774/774 |
| `Goodb.Migrations.Tests` / `.FunctionalTests` | 304/304 / 53/53 |
| `Goodb.Parity.Tests` | 214/214 |
| `Goodb.LanguageServer.Tests` | 80/80 |
| `FunctionalTests` / `Core` / `Provider.PostgreSql` | 21/21 / 20/20 / 15/15 |
| `Goodb.Language.AotSmokeTests` | exit 0 |
| `Goodb.Spatial.PostgreSql.Tests` | exit 0, **0 testes** |
| `dotnet csharpier check .` | 1048 arquivos, sem apontamentos |
| `dotnet format --verify-no-changes --no-restore` | exit 0 (avisa que houve warnings ao carregar o workspace) |
| Benchmarks SQLite e PostgreSQL, `-- --filter '*' --job dry` | exit 0 |

No laço "todo projeto em `tests/`", três saem com exit 1 e não são falhas de teste: `Goodb.Testing.PostgreSql` é uma
biblioteca, e os dois projetos de benchmark sem `--filter` só listam os benchmarks. Por isso rodei o dry à parte.

**AOT:** `dotnet publish tests/Goodb.Aot.SmokeTests -r linux-arm64 -c Release` sem warnings; executado contra
`postgres:17-alpine` na porta 5432, exit 0 nos dois bancos, com a leitura nova por chave composta. Foi rodado antes dos
dois últimos commits, que só mexem em testes de conformidade, no `.goml` de replay e na spec.

**Sabotagens** (desfiz o núcleo, vi o teste falhar, restaurei): join só pela primeira coluna; coleção amarrada só pela
primeira; comparação só da primeira; partes casadas pelo nome da coluna; colunas guardadas rebaixadas sem a informação
guardada; entidade do parâmetro sem checagem; sem `ORM343`; parte de chave simples comparada inteira. Todas falharam
como esperado. A correção do parâmetro entre módulos não teve sabotagem separada, mas o teste falhava antes dela.

## Revisões

- **1ª rodada: REPROVADO** pelas duas. Partes casadas pelo nome da coluna (errava em troca ou rename), dependência
  `Expressions` → `Query`, parâmetro de outro módulo, colisão com `<E>Key`, comparação de parte de chave simples.
  Corrigido.
- **2ª rodada:** backend ainda REPROVADO (o parâmetro entre módulos resolvia a entidade no módulo errado). Corrigido.
- **Final:** `architecture-reviewer` APROVADO COM RESSALVAS (sobre `82fe2667`); `backend-reviewer` APROVADO (sobre
  `56388f68`).
- **Os commits depois de `56388f68` não foram revisados:** testes, uma linha na spec e a remoção de uma propriedade
  `KeyModule` que eu tinha deixado em `OrderTerm` por engano.

Ressalvas que ficaram abertas:

- `KeptColumn` e `MemberShape` descrevem a mesma coisa em dois formatos.
- `Operand.Sql` expõe só a primeira coluna de um operando composto, o que é um risco para quem usar sem olhar.
- `UnitScope` está com cerca de 1100 linhas.
- `OrphanQuery` duplica o SQL de `OrphanedRows`.
- O tipo da chave é o nome da entidade, e "são várias colunas" é deduzido de uma falha do `TypeMap`.
- `ModuleNames.Entities` pode invalidar o cache incremental de todos os arquivos (não medi).
- Há um `condition` alterado dentro de loop em `KeyMatch` e `SchemaFill`.

## O que não foi verificado

- O CI do GitHub não foi verificado.
- Os testes de migration com banco real são só PostgreSQL, porque o `apply` é PostgreSQL. Em SQLite, o DDL gerado é
  exercido pela conformidade, e o lowering por testes unitários; não apliquei migration num banco SQLite.
- Compartilhar coluna entre a chave do dono e uma referência, e referir um `@unique`: não comecei. O modelo de pares não
  impede nenhum dos dois.

## Fora da tarefa

Não encontrei defeito fora da tarefa que eu tenha reproduzido e deixado sem corrigir.
