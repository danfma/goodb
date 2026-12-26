# Feature 040, segunda parte: referência que compartilha membros do dono

Data: 2026-12-26. Branch `040-shared-parts`, criada a partir de `040-composite-references` (53b99b8b), porque
`origin/main` (8a520aae) ainda não tem a 040. Último commit, já enviado: **17af4a19**. Nada foi feito na `main`,
e nenhum PR foi aberto. Um PR desta branch contra a `main` leva junto a primeira parte.

## O que foi feito

`student: Student(tenant_id: tenant_id);` gera `FOREIGN KEY (tenant_id, student_id) REFERENCES student (tenant_id, id)`.

- Compilador e gerador: sintaxe, resolução das colunas, diagnósticos ORM350 a ORM354, joins, navegação, coleções,
  shapes, comparações, ordenação, `with`, upsert e posições de `List`.
- Migrações: o `.goml` lê a mesma forma; replay, `create`, `keep`/`restore`, rename dos dois lados e tradução para SQL.
- Gramáticas tree-sitter e TextMate (`.goql` já aceitava a forma; `.goml` precisou mudar), cópia do Zed e o pin da
  gramática `goml` em e4de76f5.
- Documentação em `docs/guides/` e em `specs/040-composite-references/spec.md`, com o exemplo.
- Conformidade nos dois bancos (dois tenants com o mesmo `id`), migrações no PostgreSQL e uma leitura no smoke AOT.
- O converter não precisou mudar: rodado sobre `tenancy.goql`, deixou o arquivo idêntico.

## Decisões (leitura mais conservadora)

1. **Atribuir `e.student = p` grava só as colunas da referência.** Quando `p` é uma chave composta, os valores das
   partes compartilhadas **são ignorados sem aviso**: a linha mantém o próprio tenant. Uma chave de outro tenant
   passa a apontar para a linha de mesmo `id` no tenant do dono, ou a FK recusa. É o que o texto aprovado pede, mas
   pode surpreender; vale confirmar.
2. **Referência opcional ausente:** as colunas compartilhadas são lidas como nulas através dela
   (`CASE WHEN coluna_própria IS NOT NULL`).
3. **Membro do dono** tem de ser obrigatório e não pode ser `@generated` nem `@concurrency`.
4. **Parte opcional do alvo não pode ser compartilhada** (ORM351).
5. **Regra PK x `@unique`:** se todos os nomes estão na chave primária, a FK vai para ela; senão é exigido um
   `@unique` exatamente sobre PK + nomes (ORM352 escreve qual adicionar).
6. **Opção de coleção escrita numa referência** (`owner:`, `key:`...) continua sendo ORM300 quando o alvo não tem
   membro com esse nome.
7. **Quando a chave primária contém o membro compartilhado,** deixar de compartilhar cria uma coluna que precisa ser
   preenchida; o `create` escreve um bloco `declare` para a pessoa completar.

## Revisões

- `architecture-reviewer`: **REPROVADO** na primeira, **APROVADO** na segunda. Achou três defeitos reais: queda do
  gerador com `NullReferenceException` ao copiar uma chave que contém referência compartilhada, ORM342 indevido ao
  compará-la, e uma migração de tipo que o `create` escrevia e o `apply` recusava.
- `backend-reviewer`: **REPROVADO** duas vezes, **APROVADO** na terceira. Achou duas partes caindo na mesma coluna
  sem diagnóstico, um erro repetido com o nome errado, violações de estilo, `x: Int? ?;` passando a ser aceito
  (regressão minha) e o custo de resolver chaves dobrando a cada nível.

Todos os pontos bloqueantes foram corrigidos.

### Observações em aberto

- **Desempenho, caso extremo:** chaves em cadeia **através de referências compartilhadas** ainda crescem
  exponencialmente. Medido pelo revisor: 0,35 s com 8 níveis, 4,5 s com 12, 54 s com 16. Não corrigi: não me parece
  um schema plausível, e guardar o resultado por entidade exige cuidado com ciclos.
- Opcionais não aplicadas: ordem de métodos estáticos; a pergunta "o alvo tem chave composta?" escrita três vezes;
  a regra de guarda em dois lugares; `SharedReference` acumulando resolução e validação.

## Comandos e resultados reais

Gate completo no commit 17af4a19:

| Passo | Resultado |
| --- | --- |
| `dotnet build Goodb.slnx -c Debug` e `-c Release` | 0 erros, 0 avisos |
| Core / Functional | 20/20, 21/21 |
| Language / LanguageServer | 774/774, 80/80 |
| Migrations.Functional / Migrations | 53/53, 304/304 |
| Parity / Provider.PostgreSql | 219/219, 15/15 |
| Providers.Conformance | 1430/1430 |
| SourceGeneration | 3323/3323 |
| Spatial.PostgreSql | 0 testes (o projeto não tem nenhum) |
| `Language.AotSmokeTests` (via `dotnet run`) | saiu com 0 |
| `csharpier check .` e `dotnet format --verify-no-changes` | limpos |

- `dotnet publish tests/Goodb.Aot.SmokeTests -r linux-arm64`: sem avisos; executado contra `postgres:17-alpine` e
  SQLite, saiu com 0. Feito em 56345027; o commit posterior só move um comentário num teste.
- `tooling/grammar/validate-grammar.sh`: passou, 88 arquivos, 0 diferenças inexplicadas (com `CC=/usr/bin/cc`).
- Uma execução anterior do gate teve 3 falhas de conformidade por timeout de leitura do Npgsql, com os revisores
  rodando suítes ao mesmo tempo. Rodando sozinho, o projeto passou inteiro.

## Teste primeiro: onde não foi seguido

A implementação principal veio **antes** dos testes dela. Compensei desfazendo cada núcleo e vendo os testes
falharem:

| Desfeito | Falhas |
| --- | --- |
| partes compartilhadas ignoradas | 13 de 28 |
| guarda da referência opcional | 2 de 12 |
| rename no replay | 2 de 16 |
| preenchimento por tenant (posição de `List`) | 1 de 12 |
| detecção de mudança no `create` | 2 de 17 (antes dava 0: reforcei o teste) |
| consulta de órfãos com todos os pares | 1 de 17 |
| tipo diferente mantém as colunas | 1 de 18 |

As correções das revisões e o stand-in de chave na migração tiveram os testes vistos falhando antes de corrigir.
A exceção é o teste de migração de tipo, coberto pela última linha da tabela.

## O que não foi verificado

- Não há teste que falhe se sair a linha que recria a FK quando **muda o tipo** de um membro compartilhado
  (`SharedMembers` em `ForeignKeysInDatabase`); não desfiz essa linha.
- Não rodei o benchmark `Dry`, o smoke AOT do language server nem os publishes `linux-x64` do CI.
- A extensão do Zed não foi aberta num editor.
- Migrações foram aplicadas em PostgreSQL; para SQLite não há `apply` (só dry-run, como já era).
- O CI do GitHub não rodou nesta branch (só dispara em `main` e PR).

## Fora da tarefa

- Um revisor relatou que `NestingLimitTests` termina em stack overflow no ambiente dele, também em 53b99b8b. Não
  reproduzi: nas minhas execuções a suíte do gerador passou inteira.
- Ambiente desta máquina: o CLI do tree-sitter só compila os parsers com `CC` definido, e um lock antigo em
  `~/.cache/tree-sitter` fazia a validação das gramáticas falhar.

Continuam fora de escopo, como diz a spec: referir um `@unique` que não inclua a chave primária.
