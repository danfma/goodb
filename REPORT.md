# Relatório: language server, terceira fatia (go to definition e hover)

**Branch:** `039-definition`, criado de `origin/main` `8a520aae`, enviado ao GitHub. Ponta: `d61f3e01`.
Histórico linear (nenhum merge), nada enviado a `main`, nenhum PR aberto.

O branch `039-names` não continha os commits novos do `main`, então criei o `039-definition` a partir do `main` e
reapliquei nele os commits da fatia dos nomes. O `main` já tinha a correção "read the disk when the editor refuses to
watch it". As fontes dos testes foram convertidas para as anotações depois do tipo (038).

## O que foi feito

### Parte A: as 9 sobras das revisões (testes primeiro, um commit cada)

1. Projeto acima da pasta aberta: observado com padrões relativos quando o editor aceita.
2. Falha ao listar uma pasta mantém os arquivos conhecidos.
3. Falha em um projeto não para os outros.
4. Lê só o que mudou no disco; ignora `bin`, `obj`, `.git`.
5. `EnableDefaultGoodbItems=false`: o projeto não é julgado e o log diz por quê; vários `.csproj` na pasta também vão
   para o log. Guia do Zed e spec 039 atualizados.
6. Conteúdo de `<Choose>` fica de fora, como grupo condicional.
7. `GoodbMigrationChecks` é lido em um só lugar; o gerador usa `ProjectCheck.Extension`.
8. O servidor termina quando o processo do `processId` termina.
9. Hipóteses:
   - **NFD/NFC:** verdadeira só em disco que não distingue a forma (macOS). Reproduzida com um store falso (ORM013) e
     corrigida. No Linux são dois arquivos.
   - **Estouro de pilha por aninhamento:** falsa. Não caiu com até 100 mil níveis; nada foi mudado.

### Parte B: definition e hover

- `textDocument/definition`: responde com o intervalo do nome declarado, no mesmo arquivo ou em outro (aberto ou não);
  `null` quando nada declara o nome.
- `textDocument/hover`: a declaração como escrita, o que ela é, o comentário acima, o tipo (parâmetro, `let`, `with`,
  alias de linha), a assinatura C# (query e mutation) e as colunas (membro). Markdown só se o cliente aceitar; o texto
  do usuário é escapado.
- A assinatura C# vem de `UnitSignature`, que o gerador também usa. Os testes de snapshot do gerador passaram sem
  mudança.
- Testes sobre todos os `.goql` do repositório: os nomes com declaração vão a ela e dela para si mesmos; o conjunto de
  colunas mostradas pelos hovers é igual ao das colunas de membros que o DDL cria.
- `smoke.sh` agora pede um definition e um hover ao executável; `measure.py` mede os dois.

## Decisões que tomei (o que estava em aberto, no sentido mais conservador)

- Não existe chamada de uma unidade por outra na linguagem (conferi parser e docs). Uma unidade só tem a própria
  declaração.
- O hover de uma unidade mostra o cabeçalho até os parâmetros, não o corpo. O de uma entidade mostra ela inteira.
- Parâmetro de lambda e membro de resultado não têm texto de declaração: o hover diz o que são (e o tipo, quando há).
- A assinatura aparece exatamente como é gerada, com `global::`.
- Membro de trait ou de entidade abstrata: uma coluna por tabela que o tem. Coleção de entidades: a coluna do elemento
  que aponta de volta. Nome ambíguo entre módulos: nenhuma coluna.
- O texto da declaração é relido do arquivo no momento do hover, para a análise não guardar nada dos arquivos fechados.
- A comparação de colunas é feita contra `DatabaseLowering`, de onde o schema snapshot é emitido, e não contra o
  objeto snapshot compilado. Só entram projetos sem erros.
- Na parte A: um `Directory.Build.props` que surge fora do que é observado só é visto na próxima abertura ou
  fechamento; sem padrões relativos, o projeto de fora é relido ao abrir ou fechar; `EnableDefaultItems` também conta
  quando `EnableDefaultGoodbItems` não está definido; um `processId` inexistente encerra o servidor.
- Corrigi o `measure.py`, que estava quebrado no `main` desde a 038.

## Limites (executável AOT, linux-arm64)

| Medida | Antes | Depois (3 rodadas, `d61f3e01`) | Limite |
|---|---|---|---|
| `initialize`, mediana | 3,2 ms | 3,3–3,4 ms | 50 ms |
| Edição até o diagnóstico, unidade, mediana | 94 ms | 93–96 ms | 100 ms |
| Edição até o diagnóstico, entidade, mediana | 96 ms | 96–99 ms | 100 ms |
| Tamanho | 7.769.232 B | 7.967.952 B | 10 MB |
| Definition, mediana / pior | — | 0,1 / 0,2 ms | 20 ms |
| Hover, mediana / pior | — | até 2,6 / 13,9 ms | 20 ms |

**A folga da edição é pequena** (até 1 ms na entidade), e o pior caso de cada rodada passa de 100 ms (104–110 ms; antes,
109–129 ms). O limite é sobre a mediana.

O hover de membro chegou a 23,2 ms no pior caso (mediana 14,7 ms); corrigi no último commit, deixando de ler as
unidades quando o schema já declara o nome.

## Comandos e resultados

Em `72997e23` (o commit antes do último):

- `dotnet build Goodb.slnx -c Debug` e `-c Release`: 0 avisos, 0 erros.
- `dotnet run -c Release --no-build --project tests/<nome>`: Core 20, Functional 21, Language 762, LanguageServer 148,
  Migrations.Functional 53, Migrations 304, Parity 207, Provider.PostgreSql 15, Conformance 1373, SourceGeneration
  3267; todos passaram. `Language.AotSmokeTests`: saída 0.
- `Spatial.PostgreSql.Tests`: **0 testes executados** (o branch não toca esse projeto).
- `dotnet csharpier check .` e `dotnet format Goodb.slnx --verify-no-changes --no-restore`: saída 0.
- Os dois benchmarks com `--filter '*' --job dry`: saída 0.
- `Goodb.Aot.SmokeTests` e `Goodb.Language.AotSmokeTests` publicados para `linux-arm64` sem avisos e executados (o
  primeiro contra `postgres:17-alpine` na porta 5432): saída 0.

Em `d61f3e01` (muda só a leitura da declaração no hover):

- Build Debug e Release sem avisos; Language 762 e LanguageServer 148; `csharpier` e `dotnet format` com saída 0.
- Publicação AOT do servidor sem avisos, `smoke.sh` e três rodadas do `measure.py`.
- As demais suítes, os benchmarks e os dois AOT smoke **não** foram repetidos.

Os testes do language server precisam do `tree-sitter` no `PATH` e de `CC=cc` nesta máquina.

## Mutação (desfazer o núcleo de cada correção)

As 9 da parte A, 6 das correções de revisão e 9 da parte B fizeram testes falhar, e o código foi restaurado. A de
"spans de declaração" precisou ser refeita porque a primeira versão não compilava. A mudança de desempenho do último
commit não tem teste que falhe sem ela: só a medição a mostra.

## Revisores

- **architecture-reviewer:** APROVADO (com ressalvas). Rodou antes das correções e não foi repetido. Corrigi a resolução
  de entidade no hover, o tipo de um `let` recusado, o registro inútil de spans, os namespaces (`Hovers`, `Units`) e
  `docs/status.md`.
- **backend-reviewer:** REPROVADO três vezes, depois **APROVADO** em `72997e23`. Os defeitos apontados (comentários no
  hover, arquivo novo tratado como outra grafia de outro, `<Choose>` com atributo, renomear só a caixa do arquivo,
  linhas em branco e ordem de membros) foram corrigidos. Ele não viu o último commit.

Ressalvas que ficaram abertas:

- Pasta que não pode ser listada, com nomes não ASCII em pastas diferentes, pode esquecer um arquivo conhecido (raro).
- Muitos arquivos com nomes não ASCII fazem pastas serem listadas várias vezes por mudança.
- `DiskSight.Sees` registra observadores apesar do nome de consulta.
- `Workspace` acumula responsabilidades; o snapshot expõe um `NameIndex` mutável; tipo e assinatura dividem a mesma
  `string`; `WrittenRange`/`RequestedPosition` também são usados pelas sessões.
- `GoodbNamingConvention` continua literal em dois lugares; `docs/architecture.md` não cita o índice de nomes.

## Não verificado

- Uso real no Zed (nem definition, nem hover, nem a renderização do markdown).
- macOS e Windows: os casos de acento e de caixa foram testados só com um store falso.
- `linux-x64` e o CI do GitHub; `tooling/packaging/verify.sh`; a validação da gramática (ela não mudou).

## Defeitos encontrados fora da tarefa

- **Tempo quadrático em cadeias longas de declarações.** Reprodução: gerar um `.goql` com `alias A0 = Int;` e
  `alias A{i} = A{i-1};` e abrir no servidor: 5,4 s com 20 mil, 134 s com 100 mil. Cadeias de `extending`/`scalar`
  (cerca de 90 s com 100 mil) e de `let` (38 s com 100 mil) se comportam do mesmo jeito.
- `Goodb.Spatial.PostgreSql.Tests` não tem testes.
