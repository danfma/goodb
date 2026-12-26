# Spec 031, peça I: migrations no SQLite

Branch `031-i-sqlite`, a partir de `origin/integration/night`, enviada até `d1d14bdd` (12 commits, sem merge). Nada foi enviado para `main` nem para `integration/night`.

## O que foi feito

- SQL de cada mudança no SQLite e `apply`, `status`, `script`, `baseline` e `mark`, como biblioteca, em `src/Goodb.Migrations`. O `SqliteMigrationDdl` atual continua ao lado (a peça H o remove).
- Mudança no lugar quando `ALTER TABLE` produz a tabela pedida. Nos outros casos, reconstrução em doze passos, dentro da transação da migration.
- `DROP CONSTRAINT` de chave estrangeira (não documentado pelo SQLite) é fixado por teste. O resultado é conferido, e se algo além da constraint sair, o comando é desfeito e a tabela é reconstruída.
- Guardas da reconstrução e do drop: recusa (`ORM249`) do que nenhuma migration declara, views e triggers de outras tabelas, objetos temporários; `ORM244` para linhas que as novas regras recusam; chaves estrangeiras conferidas antes do commit e religadas depois; contagem e valores das linhas comparados após a cópia.
- Histórico `goodb_migration_history` configurável e lock de execução em arquivo `<banco>.goodb-lock`.
- Cadeias aleatórias rodando no SQLite, com linhas.
- Diagnóstico novo: só `ORM249`, que a spec já previa (registrado em `AnalyzerReleases.Unshipped.md`).

## Decisões em pontos que a spec deixava abertos

Estão escritas na spec, em "What was left open, and how SQLite reads it". As principais:

- Chaves estrangeiras desligadas em toda migration transacional, para que um drop nunca apague linhas em cascata.
- `remove constraint` nunca vai para o script (`ORM243`); reconstrução também não é scriptável.
- A reconstrução preserva o rowid e o maior número dado por chave `@generated`; o que `ANALYZE` mediu não é preservado.
- Tabela de histórico com formato errado é recusada (`ORM246`), mesmo vazia.

## Defeitos encontrados e corrigidos durante o trabalho (todos com teste)

- Um `check` e uma chave estrangeira com o mesmo nome: `DROP CONSTRAINT` removia o `check` sem erro.
- Um bloco `sql` que ligava `legacy_alter_table` ou `ignore_check_constraints` cegava as guardas, no `apply` e no script.
- A guarda da reconstrução comparava a coluna referenciada pelo nome novo antes do rename.
- Um número com ponto em um `default` fazia a reconstrução recusar.
- O script apagava uma tabela lida por uma view.
- Uma consulta dentro de um bloco `sql` parava na primeira linha: um erro em linha posterior se perdia e os comandos seguintes eram executados e confirmados.
- O helper de teste que roda o script engolia erros de comandos posteriores.

## Comandos e resultados (sobre `d1d14bdd`)

- `dotnet build Goodb.slnx -c Debug` e `-c Release`: 0 avisos, 0 erros.
- `dotnet run -c Release --no-build --project tests/<nome>`, tudo sem falha: Core 20; FunctionalTests 21; Language 808; LanguageServer 101 (100 ok, 1 ignorado); Migrations.Functional 53; Migrations 317; Parity 217; Provider.PostgreSql 15; Providers.Conformance 1483; SourceGeneration 3353.
- `Goodb.Spatial.PostgreSql.Tests` roda **0 testes**. `Goodb.Language.AotSmokeTests` não imprime totais.
- `dotnet csharpier check .`: 1143 arquivos, sem diferença. `dotnet format --verify-no-changes`: sem diferença (imprime um aviso de carga do workspace).
- `dotnet publish tests/Goodb.Aot.SmokeTests -r linux-arm64 -c Release`: nenhum aviso. Binário executado contra `postgres:17-alpine` na porta 5432: saída 0.
- Cadeias no SQLite (rodada de 035454f4, antes das correções menores seguintes): 400 cadeias, 1081 migrations aplicadas, 264 com `todo`, 8 encerradas por recusa avisada, 0 falhas. A suíte de conformidade completa, que as inclui, passou na versão final.

## Revisões

- `architecture-reviewer`: REPROVADO (o planejador do SQLite importava o namespace do PostgreSQL), corrigido, depois **APROVADO**. Os commits posteriores a essa aprovação (layout, testes, a correção da consulta) não voltaram a esse revisor.
- `backend-reviewer`: REPROVADO duas vezes (guardas cegadas por bloco `sql`; depois regras de layout e `var`), corrigido, **APROVADO** sobre `d1d14bdd`.

## Verificação por mutação

As guardas e as correções de revisão foram desligadas uma a uma para ver o teste falhar, e restauradas. A primeira rodada mostrou guardas sem teste que as segurasse (religar as chaves estrangeiras, trigger que cita coluna removida, religar os pragmas no script); os testes foram acrescentados e passaram a falhar sem a guarda.

Sem teste que falhe sozinho:

- A comparação dos fatos das colunas após `DROP CONSTRAINT`: a comparação das regras já pega os mesmos casos. É defesa redundante.
- A conferência de linhas e valores após a cópia da reconstrução: não há como provocar a perda que ela detecta. É rede de segurança.

## Observações abertas

- `SqliteRebuild`: o nome antigo da coluna referenciada é deduzido da chave primária. Com chave composta, a reconstrução é recusada sem necessidade (lado seguro).
- `MigrationRun`: falha ao restaurar a sessão depois da última migration não é registrada.
- A consulta sugerida pelo `ORM244` usa os nomes novos das colunas, que depois do rollback ainda são os antigos.
- O script não recusa de antemão coluna com default de "agora" em tabela com linhas: o comando falha ali e o `-bail` para.
- `RowsThatRefuse` exige SQLSTATE, que no SQLite não é usado. `IHistoryRecords.RewriteSqlAsync` tem implementação padrão vazia.
- `Applying/Sqlite` é um namespace plano com classes grandes; caberiam subnamespaces.

## Não verificado

- Os scripts gerados não foram rodados em um shell `sqlite3` da mesma versão da biblioteca. Os testes os executam pela biblioteca embutida (3.54.0), parando no primeiro erro como o `-bail`. O `sqlite3` do sistema é 3.46.1.
- Os outros publishes AOT do CI (Language, language server), o smoke de benchmarks e a verificação de pacotes não foram rodados.

## Fora da tarefa

- `SqliteLockTests.Write_waits_for_a_session_that_is_reading` falhou em rodadas de mutação feitas com a máquina carregada, e passou na suíte final. Parece sensível a tempo; não reproduzi isoladamente nem investiguei.
