# 039, segunda fatia: o que cada nome é, e a cor dele

Branch `039-names`, publicada no `origin` (último commit `1a425ff0`). Nenhum PR aberto, nada em `main`.

## Antes de integrar: o `origin/main` andou

A branch saiu de `039-language-server`, porque no começo o `origin/main` não continha a 039. Depois trouxe o `main`
até `13c8021d` (commit `8e10ba9d`), para ter as coleções de valores (037) e as regras novas de cor.

No fim da tarefa o `origin/main` estava em `8a520aae`, já com a primeira fatia do servidor e com a sintaxe da 038
(migrações agora `.goml`). **Não trouxe esse conteúdo**: a tarefa não pediu e ele muda a sintaxe. Fiz só um ensaio
com `git merge-tree` (sem tocar na árvore): há conflitos, entre eles em `UnitParser.cs`, `SchemaParser.cs`,
`AliasSyntax.cs`, `CollectionMemberReader.cs`, `WorkspaceDiagnosis.cs`, `DocumentSynchronization.cs` e
`editor-integration.md`. O índice de nomes tem chamadas dentro dos parsers, então a integração pede uma tarefa
própria, com a suíte inteira. O `highlights.scm` do tree-sitter não apareceu como alterado entre `8e10ba9d` e
`origin/main`.

## O que foi feito

| Commit | Conteúdo |
|---|---|
| `e51110c7` | Pedidos: o resultado do `ProjectCheck.Run` é o snapshot que todos leem; cada pedido é um tipo (`ILanguageRequest`); `$/cancelRequest`, `ContentModified` |
| `39babfa4` | Índice de nomes em `src/Goodb.Language/Names/` |
| `859fb8a4` | `textDocument/semanticTokens/full` e `workspace/semanticTokens/refresh` |
| `e15ba58f` | `semantic_token_rules.json`, teste contra o `highlights.scm`, CLI do tree-sitter no job `build` do CI |
| `d54340b9` | Guia do Zed, spec 039, `editor-integration.md`, README, `status.md` |
| `e73e0cb9` | Nomes gravados só para documentos abertos (correção de regressão de tempo) |
| `acb1626f`, `1a425ff0` | Correções dos revisores |

Para ligar as cores: `{ "languages": { "GoodbQL": { "semantic_tokens": "combined" } } }`. Não usar `full`.

## Decisões

- **Transporte próprio, sem `StreamJsonRpc`.** Medido em `linux-arm64` com a 2.26.154: executável de 7.635.216 para
  10.554.112 bytes (acima do limite de 10 MiB da spec), `initialize` de 3,60 para 4,92 ms (mediana de 40), e o
  `SystemTextJsonFormatter` gera IL2026/IL3050, que só sumiriam com supressão.
- **Posições.** A tarefa dizia para acrescentar aos modelos do parser as posições que faltavam. Na maior parte, os
  parsers gravam a posição direto no índice (opcional), e só o que o planejamento precisa foi para os modelos. Assim o
  build não carrega posições que não usa.
- **Índice só dos documentos abertos.** Gravar os 52 arquivos do projeto de conformidade levava a edição de 92 para
  127 ms, acima do limite de 100 ms. Com o filtro ficou em 93–95 ms. Definition e hover vão precisar só do documento
  aberto como origem; as declarações em outros arquivos continuam vindo dos modelos. *Find references* vai precisar
  de um índice completo.
- **Declaração de parâmetro de lambda sobre valores** tem o token `variable` (as queries pintam assim); os usos são
  `variable.readonly` → `variable.special`.
- **`Set`, `List`, `Bag`, `Map`** não têm token: ficam com a cor do tree-sitter.
- **Nada dentro de `sql`**: blocos `sql` só existem em migrações, que ainda não têm tokens.
- **CI:** sem a CLI do tree-sitter o teste de cores é pulado localmente e falha quando `CI` está definido; por isso
  instalei a CLI (mesma versão e sha256 do job `grammar`) no job `build`.

## Diferenças de cor em relação às queries

A lista, com o motivo de cada uma, está em `tests/Goodb.LanguageServer.Tests/Highlighting/differences.txt` (7 entradas):
`@check` com mais de oito operadores; `let` sozinho num `select { … }`; `let` devolvido inteiro (`select next`, `n`);
alias de linha sozinho (`where p is null`); e um fixture da gramática que dá à linha o nome de um parâmetro, o que a
linguagem recusa. `owner.name` e um membro chamado `Length` não aparecem como diferença em nenhum `.goql` do repositório.

## Medidas (executável AOT, `linux-arm64`)

"Antes" é o executável publicado antes das mudanças, medido de novo lado a lado, com o mesmo script.

| O quê | Antes | Depois |
|---|---|---|
| Tamanho | 7.635.216 bytes | 7.768.720 bytes (+133.504) |
| `initialize`, mediana de 20 | 3,1–3,2 ms | 3,2–3,3 ms |
| Edição → diagnóstico, conformidade (52 arquivos), mediana | 92–93 ms | 93–95 ms (pior 109) |
| Edição → diagnóstico, 1.000 entidades, unit / entidade | 32 / 25 ms | 39 / 25 ms |
| Tokens, maior arquivo da conformidade (`nesting.goql`, 6.082 tokens) | — | mediana 2,1–2,2 ms, pior 3,0 |
| Tokens, arquivo com 1.000 entidades (6.010 tokens) | — | mediana 2,5–2,6 ms, pior 6,1 |

O "antes" de 1.000 entidades é o da primeira medição; na repetição final o script parou no executável antigo ao pedir
tokens, que ele não tem, antes de imprimir essas linhas. O tempo de tokens é o do pedido com o projeto já analisado;
**não medi edição → tokens**, que deve ser a análise mais o pedido.

**Gerador** (projeto de conformidade): saída idêntica byte a byte (615 arquivos de todos os projetos), alocação
437,07 MB antes e depois, mediana 290–298 ms antes e 290–298 ms depois.

## Comandos e resultados (código final, `1a425ff0`)

- `dotnet build Goodb.slnx` em Debug e Release: 0 warnings, 0 erros.
- Cada projeto de teste com `dotnet run -c Release --no-build`: Core 20, FunctionalTests 21, Language.AotSmokeTests
  (saída 0), Language 695, LanguageServer 100, Migrations.Functional 53, Migrations 290, Parity 207,
  Provider.PostgreSql 15, Providers.Conformance 1292, SourceGeneration 3180: todos passaram. Spatial tem 0 testes.
  `Goodb.Testing.PostgreSql` sai com 1 porque é biblioteca de apoio, não projeto de teste.
- `dotnet csharpier check .` e `dotnet format Goodb.slnx --verify-no-changes --no-restore`: saída 0.
- Publicação AOT `linux-arm64` de `Goodb.Aot.SmokeTests`, `Goodb.Language.AotSmokeTests` e do servidor: 0 warnings.
  `Goodb.Aot.SmokeTests` contra `postgres:17-alpine` na porta 5432: saída 0. `smoke.sh` do servidor: passou.
- `python3 -I tooling/language-server/measure.py`: saída 0, dentro dos limites.

## Revisores

Os dois **reprovaram** na primeira rodada e **aprovaram** depois de `acb1626f`.

Achados corrigidos: um `with` repetido derrubava a análise do projeto inteiro (regressão minha); um `scalar` era dado
como declarado numa entidade homônima de outro módulo; dependência circular `Requests` ↔ `Sessions`; regra de busca de
entidade duplicada; falha de um follower descartava a análise; `refresh` com `params: null`; nome e linhas em branco.

Ficam abertas, sem bloquear:
- `AliasLocation` e `MemberLocations` são alocados também no build (pequeno; a alocação medida não mudou).
- O `try` em volta dos followers cobre todos juntos. Com um segundo follower, convém isolar cada um.

Conferi por mutação, num clone à parte, que os testes falham sem: o isolamento do follower, o mapa de bindings, a
declaração do scalar, o filtro do índice (nos dois lados), a regra da lambda, o `refresh` sem `params` e a leitura da
capacidade de refresh.

## Não verificado

- **As cores não foram vistas em nenhuma tela.** O teste compara o JSON de estilos com as queries.
- O Zed não foi executado: nem o `refresh`, nem a combinação com o tema. Não achei na documentação uma versão mínima
  do Zed para `semantic_tokens`.
- O CI do GitHub não foi observado; o passo novo de instalação do tree-sitter nunca rodou lá.
- `linux-x64`, macOS e Windows.
- Definition e hover não foram começados, como pedido.

## Defeitos fora da tarefa

- `Goodb.SourceGeneration.Tests` em **Debug**, em `linux-arm64`, derruba o processo por estouro de pilha em
  `NestingLimitTests` (`dotnet run --project tests/Goodb.SourceGeneration.Tests`). Em Release passa. O revisor de
  arquitetura relatou o mesmo no commit base `8e10ba9d`.
- `tooling/grammar/fixtures/edge-cases.goql` (`query by_id(group: Int) { from group in Entry … }`) é aceito pela
  gramática e recusado pela linguagem.
- As falhas das queries do tree-sitter listadas acima continuam: não mexi em gramática nem em queries.
