# Referências e coleções

Referências para uma única entidade, regras de exclusão de chave estrangeira, chaves compostas e com membros compartilhados, coleções de entidades, coleções de valores e tabelas de coleção.

## Referências

Uma referência simples é escrita como o tipo da entidade alvo, com `?` quando pode estar ausente:

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String;
}
-->

<!-- example:name post_refs -->
<!-- example:uses user -->
```goql
entity Post {
  id: Uuid @primary
  author: User
  reviewer: User?
}
```

A entidade gerada guarda a chave tipada do alvo, e não o alvo em si nem um `<Ref>Id` cru: `UserKey Author` e `UserKey? Reviewer` (com `post.Author.Id`), ou `<Entity>By<Parts>` para uma chave unique alternativa. Para ler o alvo, uma query cita o que precisa dele e o recebe na mesma ida ao banco:

<!-- example:uses user, post_refs -->
```goql
query posts_with_author() {
  from p in Post
  where p.author.email != ""
  select p { id; author: { email } }
}
```

### Chaves estrangeiras

Uma referência simples é uma chave estrangeira nos dois bancos, chamada `{table}_{column}_fkey` (com um `_{column}` para cada coluna de uma chave composta), como `article_writer_id_fkey` (um nome com mais de 63 bytes, o limite do PostgreSQL, mantém o começo e termina em um hash). `@foreign_key(name: "…")` depois do tipo, ou depois de `by (…)`, dá outro nome, usado exatamente como escrito: `writer: Author @foreign_key(name: "fk_article_writer")`. O nome, de no máximo 63 bytes a menos que o projeto seja só de SQLite, é tudo o que ele recebe (`ORM625`): as colunas e o alvo são os da referência. Ele é recusado em um valor ou uma coleção (`ORM626`) e em uma `external entity` (`ORM627`), e duas constraints de uma tabela não podem ter o mesmo nome (`ORM032`). A coluna tem o tipo da chave. Sem `@when_deleted`, uma escrita que referencia uma linha inexistente falha, assim como a exclusão de uma linha referenciada (a regra padrão, `NO ACTION`).

`@when_deleted(delete)`, `@when_deleted(null)` e `@when_deleted(restrict)` escolhem a regra `ON DELETE` da chave estrangeira:

<!-- example:goql
entity Account {
  id: Uuid @primary;
}

entity Lead {
  id: Uuid @primary;
}

entity Plan {
  id: Uuid @primary;
}
-->
```goql
entity Contract {
  id: Uuid @primary
  account: Account @when_deleted(delete)   # ON DELETE CASCADE: deleting the account deletes its contracts
  lead: Lead? @when_deleted(null)          # ON DELETE SET NULL: deleting the lead clears lead_id
  plan: Plan @when_deleted(restrict)       # ON DELETE RESTRICT: deleting the plan is refused immediately
}
```

- **Onde vai.** Apenas em uma referência para uma única entidade que produza uma chave estrangeira (inclusive em uma `abstract entity`, em um `trait` e apontando para uma `external entity`). É recusada em membros de valor, coleções, membros de `external entity` e com qualquer palavra que não seja `delete`, `null` ou `restrict` (`ORM595`). Não aceita prefixo de banco e não pode ser repetida (`ORM107`).
- **Requisitos de `null`.** `@when_deleted(null)` exige uma referência opcional (`Target?`), e nenhuma das colunas limpas na exclusão pode fazer parte da chave primária (`ORM596`).
- **Colunas compartilhadas.** Para uma [referência que compartilha colunas do dono](#referências-que-compartilham-membros-do-dono) (`Lead? by (tenant_id shared, id)`):
  - `@when_deleted(delete)` emite `ON DELETE CASCADE` no PostgreSQL e no SQLite, sem restrição.
  - `@when_deleted(restrict)` emite `ON DELETE RESTRICT` no PostgreSQL e no SQLite, sem restrição.
  - `@when_deleted(null)` emite `ON DELETE SET NULL ("lead_id")` (PostgreSQL 15+), limpando só as colunas próprias da referência (ou, quando todas as partes são compartilhadas, as colunas opcionais compartilhadas do dono) e mantendo intactas as colunas compartilhadas obrigatórias do dono. Como o SQLite não tem `SET NULL` restrito a colunas, é `ORM597` a menos que o projeto defina `<GoodbDatabases>PostgreSql</GoodbDatabases>` (um `ON DELETE SET NULL` simples funciona nos dois bancos quando todas as colunas da chave estrangeira são limpas).
- **O que o banco faz sozinho.** As ações de cascade e set-null são executadas pelo motor do banco, fora das queries e mutations geradas pelo Goodb:
  - **Policies de row-level security não as detêm.** No PostgreSQL, `ON DELETE CASCADE` e `ON DELETE SET NULL` ignoram `postgres::policy` (inclusive `force: true`): excluir uma linha pai exclui ou anula as linhas que a referenciam mesmo quando uma policy as esconde da sessão atual.
  - **Um membro `@concurrency` contado não conta.** `ON DELETE SET NULL` atualiza as linhas que referenciam sem incrementar a versão `@concurrency` delas.
  - **A contagem de linhas afetadas é só a da tabela excluída.** Uma mutation `delete` retorna o número de linhas removidas da própria tabela, não as filhas excluídas em cascata ou anuladas.
  - **Triggers disparam.** Triggers `AFTER DELETE` e `AFTER UPDATE` do banco nas tabelas que referenciam disparam quando linhas são excluídas em cascata ou anuladas.
  - **Um índice sobre a referência importa para a velocidade.** Excluir uma linha referenciada procura as linhas que a referenciam pelas colunas da chave estrangeira. Sem um índice (`account: Account @index @when_deleted(delete)`), tanto o PostgreSQL quanto o SQLite varrem a tabela que referencia a cada exclusão do pai.
  - **Instruções de dados `delete` de migration no SQLite.** As migrations do SQLite rodam com `PRAGMA foreign_keys = OFF` (necessário para reconstruir tabelas), então uma instrução de dados `delete` de `.goml` em uma migration não dispara `ON DELETE CASCADE` nem `ON DELETE SET NULL`; a verificação de chaves estrangeiras antes do commit recusa filhos órfãos (`ORM244`). Exclua ou limpe as linhas filhas explicitamente antes de excluir os pais em migrations do SQLite. No PostgreSQL, as ações `ON DELETE` rodam normalmente durante instruções `delete` de migration.

`@checked_at(commit)` faz a chave estrangeira ser verificada no fim da transação, e não a cada instrução. Duas entidades podem então precisar uma da outra, quando as duas linhas são gravadas em uma única transação:

```goql
entity Team {
  id: Uuid @primary
  captain: Player @checked_at(commit)   # DEFERRABLE INITIALLY DEFERRED
}

entity Player {
  id: Uuid @primary
  team: Team
}

mutation found_team(team: Uuid, captain: Uuid) {
  atomic {
    insert Team t { t.id = team; t.captain.id = captain }
    insert Player p { p.id = captain; p.team.id = team }
  }
}
```

- **Onde vai.** Onde `@when_deleted` vai, em qualquer ordem com ele, nos dois bancos. `commit` é a única palavra aceita, e uma `external entity` não o aceita (`ORM684`). Não aceita prefixo de banco e não pode ser repetido (`ORM107`).
- **Com `@when_deleted`.** `delete` e `null` agem na hora, como sem ele. `restrict` é sempre verificado na hora, então os dois juntos são `ORM685`. Sem `@when_deleted`, a exclusão de uma linha referenciada é recusada no commit, a menos que até lá nada mais a referencie.
- **Onde a falha aparece.** No commit: [o que `CommitAsync` lança e o que sobra](sessions-and-transactions.md#um-commit-que-o-banco-recusa). Sem uma transação, cada instrução é uma, e falha por si. Portanto, grave linhas que precisam uma da outra em uma [transação](sessions-and-transactions.md#várias-units-uma-transação) ou em um bloco [`atomic`](sessions-and-transactions.md#tudo-ou-nada-atomic): não se promete que dois comandos de uma mutation sem um deles sejam uma única transação, e no SQLite são duas.
- **Um `unique` não o aceita.** O SQLite não tem isso, e o PostgreSQL não deixa nenhum `matched by` usar um.

Uma referência guarda a chave do alvo, então uma referência simples a uma entidade sem chave é um erro de build (`ORM166`): marque um membro do alvo com `@primary`, ou declare um membro de valor no lugar. Uma referência a uma entidade abstrata também é um erro (`ORM096`).

- **Sem índice no PostgreSQL.** O PostgreSQL não indexa a coluna que referencia por conta própria, e o Goodb não cria o índice. Sem ele, um filtro pela referência, a leitura de uma coleção e a exclusão de uma linha referenciada varrem a tabela. Declare-o onde isso importa: `writer: User @index`, ou [`index(writer, …)`](../../guides/types-and-constraints.md#indexes) no bloco `rules` da entidade.
- **Referências nas duas direções.** Uma entidade pode referenciar a si mesma, e duas entidades, uma à outra. As constraints são verificadas a cada instrução, então, onde duas linhas precisam uma da outra, há duas saídas. Dê a uma das duas referências `@checked_at(commit)`: as duas podem ser obrigatórias, e uma transação insere primeiro a linha que a tem e depois a outra, ou as exclui na ordem inversa. Ou torne uma delas opcional (`Team?`): insira essa linha primeiro sem ela e depois a preencha. Excluí-las exige o mesmo passo no sentido contrário. Uma linha com uma referência obrigatória à própria entidade só pode ser inserida referenciando a si mesma ou uma linha que já existe, a menos que a referência tenha `@checked_at(commit)`.
- **SQLite.** O provider liga `foreign_keys` em cada conexão que abre e recusa uma connection string com `Foreign Keys=False`. Outras ferramentas que gravam no mesmo arquivo precisam ligá-lo por conta própria.

#### Bancos criados por versões anteriores e mudança de regras de exclusão

`EnsureCreated` dá chaves estrangeiras às tabelas que cria e deixa como está uma tabela que já existe.

Uma migration cria a chave estrangeira junto com a referência, e mudar `@when_deleted` recria a chave estrangeira (ela não apaga dados por si só e não exige `--allow-destructive`). Quando linhas do banco apontam para nada, o que pode acontecer onde uma referência é adicionada por `restore` ou uma tabela é reconstruída, o `apply` falha com `ORM244`, cita a tabela e a coluna e não muda nada daquela migration. A mensagem traz a query que lista essas linhas; aqui, para `writer: Author` da entidade `Article` do módulo `app`:

```sql
SELECT child.*
FROM "app"."article" AS child
LEFT JOIN "app"."author" AS parent ON parent."id" = child."writer_id"
WHERE child."writer_id" IS NOT NULL AND parent."id" IS NULL;
```

Corrija cada linha (aponte-a para uma linha que exista, defina-a como `NULL` se a referência for opcional, ou exclua-a) e aplique de novo.

Mudar só o `@checked_at` altera a chave no PostgreSQL, que não lê nenhuma linha (`ALTER CONSTRAINT`), e reconstrói a tabela no SQLite. O PostgreSQL então mantém um `ON DELETE` que só o banco tem.

- **Locks do PostgreSQL.** Adicionar uma chave estrangeira (`ALTER TABLE … ADD CONSTRAINT … FOREIGN KEY`) obtém `SHARE ROW EXCLUSIVE` na tabela que referencia e na referenciada enquanto o PostgreSQL varre cada linha para validar a constraint, bloqueando escritas concorrentes nas duas. Mudar uma regra primeiro executa `DROP CONSTRAINT` (que obtém `ACCESS EXCLUSIVE`, bloqueando leituras e escritas até a transação da migration receber commit) e depois valida a chave estrangeira recriada na mesma transação. Em uma tabela grande e movimentada, use uma migration `declare { … } run { postgres::sql { … } }` que adicione a constraint substituta com `NOT VALID`, execute `ALTER TABLE … VALIDATE CONSTRAINT` (que obtém apenas `SHARE UPDATE EXCLUSIVE`) e remova a chave antiga.
- **SQLite.** Adicionar uma nova referência de uma coluna com `@when_deleted` roda no lugar (`ADD COLUMN … REFERENCES … ON DELETE …`) e pode ser gerado como script. Mudar `@when_deleted` ou `@checked_at` em uma referência existente reconstrói a tabela (o `apply` roda com `PRAGMA foreign_keys = OFF`, preservando cada linha filha; o `script` recusa a reconstrução com `ORM243`).

Um banco assumido por [`baseline`](../../guides/existing-databases.md#migrations-the-baseline) pode não ter uma chave estrangeira que o schema tem (ou ter uma regra `ON DELETE` ou um momento de verificação diferente em uma referência ou tabela de coleção): o `baseline` a lista, e nenhuma migration a adiciona depois. Quando falta no banco qualquer chave estrangeira declarada (com ou sem `@when_deleted`, tabelas de coleção incluídas), o `status` informa `Diverged` (`ORM645`); quando uma chave estrangeira existente tem uma regra `ON DELETE`, um momento de verificação ou uma chave referenciada diferente da declarada, o `status` informa `Diverged` (`ORM598`). Os dois imprimem a instrução SQL (`ALTER TABLE …` no PostgreSQL) ou as instruções de reconstrução do SQLite (execute `PRAGMA foreign_keys = OFF` antes do `BEGIN`, reconstrua a tabela dentro da transação com a cláusula impressa, execute `PRAGMA foreign_key_check`, `COMMIT`, e execute `PRAGMA foreign_keys = ON` depois do `COMMIT`, porque o SQLite ignora `PRAGMA foreign_keys` dentro de uma transação), usando os nomes daquele banco, para que você possa adicionar ou substituir a chave estrangeira diretamente e levar o `status` de volta a `UpToDate`. Onde o schema não declara regra de exclusão e o banco já tem uma (como `ON DELETE CASCADE` em um banco adotado), ou não declara `@checked_at(commit)` e o banco tem `DEFERRABLE INITIALLY DEFERRED`, o `status` emite no máximo uma observação e nunca falha.

### Referências a uma chave composta

Uma referência a uma entidade com `primary(a, b)` no bloco `rules` é escrita como qualquer outra. Ela é guardada em uma coluna para cada parte da chave:

```goql
entity Slot {
  row: Int
  column: Int
  label: String
  reservations: Set<Reservation>

  rules {
    primary(row, column)
  }
}

entity Reservation {
  id: Uuid @primary
  slot: Slot      # slot_row, slot_column
  moved: Slot?    # moved_row, moved_column
  day: Date

  rules {
    unique(slot, day)
  }
}
```

- **Colunas.** Na ordem da chave, cada uma do tipo da sua parte, com o nome formado pela referência e pela parte segundo a convenção de nomes (o membro da parte, não o `@column` dele). Uma única chave estrangeira cobre todas, e o banco recusa uma linha cujos valores não estejam juntos em uma mesma linha do alvo.
- **Uma parte que é uma referência** dá as colunas daquela referência, até o fim (`booking_seat_row`). Uma chave que leva de volta a si mesma é `ORM340`; uma parte que não leva a nenhuma chave, ou uma chave com mais de 32 colunas, é `ORM165`.
- **Opcional.** `?` torna todas as colunas opcionais, e um `check` mantém todas nulas ou todas preenchidas.
- **`@column`** nomeia uma coluna, então não pode ser escrito em uma referência dessas (`ORM341`). Um `check` e o `where:` de um índice não podem citá-la inteira (`ORM342`): eles leem uma parte dela, como em `check((kind == "Class") == (room.id is not null))`. Uma parte que uma referência opcional compartilha não tem valor ali enquanto a referência é nula, como em uma query.
- **C#.** Toda entidade com chave primária ganha um `readonly record struct <Entity>Key(…) : IEntityKey<Entity>` (também para chaves de uma parte, por exemplo `UserKey(Guid Id)`), e todo `unique` alternativo incondicional que não contenha a chave primária inteira ganha `<Entity>By<Parts>(…)` (por exemplo `RoomByTenantIdAndCode(Guid TenantId, string Code)`). Quando uma chave `by (…)` contém a chave primária inteira (como `(tenant_id, id)` em um `Student` de PK única), o tipo em C# é `<Entity>Key`. A entidade guarda `SlotKey Slot` (sem `SlotRow`/`SlotColumn` ao lado), não tem conversão implícita a partir de valores crus e carrega um `System.Text.Json.Serialization.JsonConverter<T>` gerado e sem reflection (JSON escalar para chaves de 1 parte, objeto JSON para chaves de várias; respeita `PropertyNamingPolicy`, `PropertyNameCaseInsensitive` e `NumberHandling`). `session.GetAsync(new SlotKey(3, 4))` infere `Slot` a partir da chave sem boxing. Colisões de nome com entidades, records, outros tipos de chave ou membros de chave geram `ORM632` (`ORM343` para colisões de entidade com PK composta; `ORM028` quando duas partes de uma chave têm o mesmo nome em C#).
- **Source generation de JSON (`JsonSerializerContext`).** Dois source generators do Roslyn no mesmo projeto não enxergam os tipos gerados um do outro: um DTO que guarda uma chave gerada dentro de um contexto `[JsonSerializable]` no mesmo projeto do schema `.goql` não faz build, com `CS0246` dentro do código gerado pelo `System.Text.Json` (`CreateValueInfo` ajuda só para uma chave sozinha, não para um DTO que a contém). Mantenha o schema `.goql` em um projeto de biblioteca de classes próprio referenciado pelo projeto da aplicação, ou coloque o valor escalar subjacente (`booking.Student.Id`) no DTO quando os dois ficam no mesmo projeto.

Uma query compara, lê e grava a referência como um todo; veja [referências a uma chave composta](../../guides/shapes-joins-and-subqueries.md#references-to-a-composite-key) (em inglês).

**Migrations** tratam a referência como um único membro sobre as colunas dela. Renomear a referência ou uma parte da chave renomeia as colunas. As colunas não podem ser preenchidas por um único valor (`= …`): adicione-a como opcional, preencha as colunas com `sql` e depois torne-a obrigatória. Uma mudança na chave de uma entidade referenciada é escrita com `declare`. As colunas de uma referência que foi mantida não acompanham a renomeação de uma parte: a parte volta a ter o nome antigo antes do `restore`.

Versões anteriores recusavam essas referências e sugeriam membros de valor: quando você substitui esses membros pela referência, o `migration create` escreve um `keep` dos membros e a referência como adicionada. Um `rename` não consegue transformar vários membros em um.

### Referências que compartilham membros do dono

`by (…)` depois do tipo de uma referência nomeia a chave exata da entidade alvo para a qual a referência aponta (a chave primária ou qualquer constraint `unique` incondicional, mesmo em uma entidade sem chave). Dentro de `by (…)`, cada parte é um membro do alvo; acrescente `shared` quando um membro do dono com o mesmo nome guarda aquela parte, ou `shared with x` quando o membro `x` do dono a guarda:

```goql
entity Room {
  id: Uuid @primary
  tenant_id: Uuid
  code: String
  name: String

  rules {
    unique(tenant_id, code)
  }
}

entity Student {
  id: Uuid @primary
  tenant_id: Uuid

  rules {
    unique(tenant_id, id)
  }
}

entity Booking {
  id: Uuid @primary
  tenant_id: Uuid
  student: Student by (tenant_id shared, id) @when_deleted(delete)  # FOREIGN KEY (tenant_id, student_id) REFERENCES student (tenant_id, id) ON DELETE CASCADE
  room: Room by (tenant_id shared, code)                             # FOREIGN KEY (tenant_id, room_code) REFERENCES room (tenant_id, code)
}
```

Isso importa tanto para referenciar chaves unique alternativas quanto para row level security: o PostgreSQL não aplica RLS ao verificar uma chave estrangeira, então incluir `tenant_id` na chave referenciada impede referências entre tenants.

- **O que é referenciado.** Toda parte da chave do alvo é listada dentro de `by (…)` (em qualquer ordem). Ela precisa corresponder à chave primária do alvo ou a uma constraint `unique` incondicional (um `unique` parcial com `where:` não pode ser referenciado). Sem uma, `ORM352` sugere o `unique` a adicionar. A chave estrangeira segue a ordem de colunas da constraint correspondente do alvo.
- **Colunas.** Partes não compartilhadas viram colunas próprias da referência (`room_code`, `student_id`); partes compartilhadas reutilizam a coluna do membro do dono (`tenant_id`).
- **O membro do dono.** Uma parte compartilhada precisa ser guardada por um membro compatível do dono, com o mesmo tipo, que não seja `Bytes`, `Json`, `JsonText`, `@generated` nem `@concurrency` (`ORM351`). Ele pode vir de um trait ou de uma `abstract entity`, várias referências podem compartilhá-lo, e ele pode ser uma referência à mesma entidade quando a parte do alvo é uma referência. As próprias partes da chave do alvo precisam ser obrigatórias (`ORM629`).
- **Uma parte do alvo que é uma referência.** Quando o dono guarda uma parte-referência da chave do alvo em um membro de valor simples, e não em uma referência à mesma entidade, nomeie a parte até o valor dela com `shared with` (`year.id shared with year_id`). Escrever `year shared with year_id` é `ORM351`, e uma parte compartilhada com ponto sempre exige `with <member>` (`ORM628`).
- **Todas as partes compartilhadas.** Uma referência pode compartilhar todas as partes da chave com membros que existem no dono por razões próprias (como `room: Room by (code shared with room_code)`, ou um filho cuja chave primária é compartilhada: `parent_id: Uuid @primary; tenant_id: Uuid; parent: Parent by (tenant_id shared, id shared with parent_id) @when_deleted(delete)`). Ela não tem coluna própria (`@column` é `ORM631`) e é gravada através dos membros compartilhados do dono. Só neste caso um membro compartilhado pode ser opcional, e então a referência também precisa ser opcional (`?`, `ORM630`): quando qualquer parte compartilhada é nula, não há relação. Se todos os membros compartilhados são obrigatórios, `?` é recusado (`ORM630`).
- **Opcional.** O `?` fica no tipo, antes do `by`: `room: Room? by (tenant_id shared, code)` (colocar `?` depois de `by (…)` ou escrever uma cláusula `by` inválida é `ORM628`). Quando a referência tem colunas próprias, só essas são opcionais; com elas nulas não há referência, não importa o que o membro compartilhado guarde.
- **Keywords contextuais.** `by`, `shared` e `with` continuam livres como nomes de entidades e membros.
- **Formas removidas.** `Student(tenant_id: tenant_id)` e `foreign key` foram removidas (`ORM105`); o `tooling/convert-annotations` reescreve `Target(a: b)` como `Target by (…)` automaticamente.
- **Parte desconhecida.** Um nome que o alvo não tem é `ORM350`.
- **C#.** `Booking` expõe `StudentKey Student` (já que `(tenant_id, id)` contém a chave primária inteira de `Student`) e `RoomByTenantIdAndCode Room`. `booking.Room.Code` compila tanto em `Booking` quanto no resultado de uma query com shape, enquanto `booking.Room.Name` só compila no resultado com shape. Referências totalmente compartilhadas também expõem na entidade a propriedade de chave tipada, montada a partir dos membros compartilhados do dono.
- **Escrita.** Uma chave dada a uma referência dessas precisa ter os valores compartilhados da linha, ou a escrita falha e não grava nada: veja [uma chave de outro dono](../../guides/shapes-joins-and-subqueries.md#a-key-of-another-owner) (em inglês).

Todo join, navegação, coleção, shape e comparação usa todos os pares. O que uma query ou uma mutation faz com uma referência dessas — incluindo parâmetros `Room by (tenant_id, code)`, `select b { id; room }`, gravação por chave (`b.room = room`) ou por partes (`b.room.code = code`) e bindings `with` de `insert` — está em [referências que compartilham membros](../../guides/shapes-joins-and-subqueries.md#references-that-share-members) (em inglês).

#### Compartilhando uma referência inteira

Quando a chave do alvo tem uma referência que o dono também tem, compartilhe-a inteira: `contract shared`, ou `contract shared with deal` quando o dono chama a sua referência de `deal`. Nenhuma coluna é adicionada para ela, e o banco recusa um term de outro contrato:

```goql
entity Contract {
  id: Uuid @primary
  tenant_id: Uuid

  rules {
    unique(tenant_id, id)
  }
}

entity Term {
  id: Uuid @primary
  tenant_id: Uuid
  contract: Contract by (tenant_id shared, id)

  rules {
    unique(tenant_id, contract, id)
  }
}

entity Bill {
  id: Uuid @primary
  tenant_id: Uuid
  contract: Contract by (tenant_id shared, id)
  term: Term? by (tenant_id shared, contract shared, id)  # FOREIGN KEY (tenant_id, contract_id, term_id) REFERENCES term (tenant_id, contract_id, id)
}
```

`term` pode ser opcional, e `contract` não (`ORM351`): com um nulo em `contract_id`, o banco aceitaria qualquer `term_id`. Não existe `contract.id shared`, e o erro diz o que escrever no lugar.

`contract shared` precisa de uma referência do dono à mesma entidade. Onde não há nenhuma que possa ser compartilhada, seja por não existir essa referência, seja por ela ser opcional enquanto `term` tem colunas próprias, guarde a coluna em um membro de valor e compartilhe-o nas duas referências, nomeando a parte até o valor dela:

```goql
entity Contract {
  id: Uuid @primary
  tenant_id: Uuid

  rules {
    unique(tenant_id, id)
  }
}

entity Term {
  id: Uuid @primary
  tenant_id: Uuid
  contract: Contract by (tenant_id shared, id)

  rules {
    unique(tenant_id, contract, id)
  }
}

entity Bill {
  id: Uuid @primary
  tenant_id: Uuid
  contract_id: Uuid
  contract: Contract by (tenant_id shared, id shared with contract_id)
  term: Term by (tenant_id shared, contract.id shared with contract_id, id)
}
```

Uma referência que tem colunas próprias não aceita um membro compartilhado opcional (`ORM351`). Então `contract_id: Uuid?` só serve com referências que compartilham todas as partes.

#### Compartilhando uma parte que é uma referência

Quando `Room` tem como chave uma referência `year: Year` e `Mark` guarda os ids de year e room como membros simples (a mesma forma com ponto funciona quando outras partes mantêm colunas próprias, como em `room: Room by (year.id shared with year_id, id)`):

```goql
entity Year {
  id: Uuid @primary
}

entity Room {
  id: Uuid @primary
  year: Year

  rules {
    unique(year, id)
  }
}

entity Mark {
  id: Uuid @primary
  year_id: Uuid
  room_id: Uuid
  room: Room by (year.id shared with year_id, id shared with room_id)  # FOREIGN KEY (year_id, room_id) REFERENCES room (year_id, id)
}
```

#### Uma chave nomeia todas as colunas que tem

Uma chave que nomeia uma referência tem todas as colunas dela, também as compartilhadas. Com `enrollment: Enrollment by (tenant_id shared, student_id shared, id)`, `unique(tenant_id, enrollment, sheet_date)` é `UNIQUE (tenant_id, enrollment_id, student_id, sheet_date)`. Uma tabela feita à mão com uma constraint unique sobre `(tenant_id, enrollment_id, sheet_date)` não tem essa constraint, então escreva só a parte:

<!-- example:goql
entity Enrollment {
  id: Uuid @primary;
  tenant_id: Uuid;
  student_id: Uuid;

  rules {
    unique(tenant_id, student_id, id);
  }
}
-->
```goql
entity Sheet {
  id: Uuid @primary
  tenant_id: Uuid
  student_id: Uuid
  sheet_date: Date
  enrollment: Enrollment by (tenant_id shared, student_id shared, id)

  rules {
    unique(tenant_id, enrollment.id, sheet_date)
  }
}
```

- `enrollment.id` é a coluna que a referência guarda para a parte `id`, e nenhuma outra. É escrita da mesma forma em `unique`, `primary`, `matched by` (`matched by s.tenant_id, s.enrollment.id, s.sheet_date`) e `.goml`. Um passo só: `a.b.c` e uma parte que a referência não tem são recusados. Uma parte que é ela mesma uma referência composta tem as colunas próprias: uma que ela compartilha é nomeada pelo membro que a guarda (`unique(grade.tenant_id, grade.enrollment)`).
- Um [índice](../../guides/types-and-constraints.md#indexes) também aceita uma parte, assim como um `unique` com `where:`, que é um índice: `index(enrollment.id, sheet_date desc)`.
- `ORM345` é um warning para uma chave que traz uma coluna compartilhada que ela não nomeia. Nomeie também o membro (`unique(tenant_id, enrollment, student_id, sheet_date)`), ou só a parte. Um projeto que trata todo warning como erro continua fazendo build com `<WarningsNotAsErrors>ORM345</WarningsNotAsErrors>`.

## Coleções

Uma coleção é o outro lado de uma referência: `posts: Set<Post>` de `User` contém os posts cuja referência aponta para aquele usuário. Ela não tem coluna, e a entidade gerada não tem membro para ela. Uma query a lê citando-a em um shape:

<!-- example:goql
entity User {
  id: Uuid @primary;
  email: String;
  posts: Set<Post>;
}

entity Post {
  id: Uuid @primary;
  title: String;
  author: User;
}
-->
```goql
query users_with_posts() {
  from u in User
  select u { email; posts: { id; title } }
}
```

Há quatro tipos de coleção.

| Tipo | No resultado | Ordem | Opções |
| --- | --- | --- | --- |
| `Set<T>` | `IReadOnlySet<T>`, comparado por chave | nenhuma | `key`, `owner` |
| `List<T>` | `IReadOnlyList<T>` | a de `order` ou `index` | `order` ou `index`, `start`, `owner` |
| `Bag<T>` | `IReadOnlyList<T>` | nenhuma | `owner` |
| `Map<K, V>` | `IReadOnlyDictionary<K, …>` | nenhuma | `key`, `owner` |

O que diz respeito à coleção fica entre parênteses depois do tipo. Um nome ali, sem aspas, é um membro do elemento:

<!-- example:name invoice_collections -->
```goql
entity Invoice {
  id: Long @primary
  lines: List<InvoiceLine>(order: [group_no desc, position])
  discounts: Map<String, Discount>(key: code)
  notes: Set<Note>
  marks: Bag<Mark>
}

entity InvoiceLine { id: Long @primary; invoice: Invoice; group_no: Int; position: Int; description: String }

entity Discount { id: Long @primary; invoice: Invoice; code: String; amount: Decimal; rules { unique(invoice, code) } }

entity Note { id: Long @primary; invoice: Invoice; text: String }

entity Mark { id: Long @primary; invoice: Invoice; text: String }
```

Nenhuma das opções vai para o banco, e nenhuma migration muda por causa delas. Elas dizem respeito à leitura, com a exceção de que [`index`](#list-com-um-index) também diz o que um `insert` grava. O `unique` que uma `key` pede é uma constraint comum. Uma opção que a coleção não aceita, uma escrita duas vezes, um nome entre aspas e opções em um membro que não é coleção não fazem build (`ORM300`).

`@order_by(…)` e `@key(…)`, que versões anteriores escreviam no membro, são `ORM105` com a nova declaração, e o [`convert-annotations`](../../guides/types-and-constraints.md#from-the-earlier-syntax) os reescreve.

### Owner

Uma coleção é lida através da única referência do elemento que aponta de volta. Sem nenhuma, não faz build (`ORM038`); com várias, `owner:` diz qual (`ORM039`):

```goql
entity User {
  id: Uuid @primary
  written: Set<Post>(owner: writer)
  edited: Set<Post>(owner: editor)
}

entity Post { id: Uuid @primary; title: String; writer: User; editor: User? }
```

O nome precisa ser uma referência simples do elemento à entidade que tem a coleção (`ORM301`). Uma entidade que herda uma coleção é essa entidade.

### Set

Um `Set<T>` no resultado é um `IReadOnlySet<T>` que compara os elementos pela chave, e por nada mais: duas notas com o mesmo texto são dois elementos. `Contains`, `SetEquals`, `IsSubsetOf` e os demais seguem essa comparação.

- A chave é a chave primária do elemento, inclusive composta, ou o membro que `key:` nomeia. Esse membro segue as regras da chave de um [`Map`](#map): obrigatório, um membro de valor, único para cada dono (`ORM178` a `ORM180`). Um elemento sem nenhuma das duas não pode estar em um `Set` (`ORM302`).
- Um shape de um `Set` precisa selecionar todos os membros da chave (`ORM303`), ou a coleção precisa ser um `Bag`. Uma referência na chave é selecionada por um shape que tenha a chave do alvo dela, como `invoice: { id }`.
- Os elementos são enumerados na ordem em que foram lidos, que não é especificada.
- O índice de que uma busca precisa é construído na primeira, então um resultado que só é enumerado custa o que um array custa, mais um objeto. Várias threads podem ler um set ao mesmo tempo.
- Um banco que não foi criado a partir do schema pode não ter a unicidade. Duas linhas com a mesma chave são então ambas enumeradas e contadas em `Count`, enquanto as operações de conjunto veem uma chave.
- O `System.Text.Json` grava um set como um array. Ele não consegue ler de volta um `IReadOnlySet<T>`.

### List

Um `List<T>` tem a ordem que `order` lhe dá: um ou mais membros do elemento, cada um ascendente, a menos que venha seguido de `desc`. Vários vão entre colchetes.

<!-- example:goql
entity InvoiceLine {
  id: Long @primary;
  invoice: Invoice;
  priority: Int;
  position: Int;
}
-->
```goql
entity Invoice {
  id: Long @primary
  lines: List<InvoiceLine>(order: [priority desc, position])
}
```

- A chave do elemento encerra a ordenação, então dois elementos iguais em todos os membros citados ainda vêm na mesma ordem em cada leitura. Um elemento sem chave primária não pode estar em um `List` (`ORM181`).
- Um membro é um membro de valor do elemento de qualquer tipo exceto `Bool`, `Bytes`, `Json` e `JsonText` (`ORM176`). Referências não são membros para ordenar.
- Os valores são ordenados como no [`order by`](../../guides/queries.md#order) de uma query: um valor ausente primeiro na ordem ascendente e por último na descendente, textos segundo a collation do banco.
- Um shape não precisa selecionar os membros que ordenam: a instrução os usa de qualquer forma.
- Um shape não pode dar a uma coleção uma ordem própria.
- Um `List` tem `order` ou [`index`](#list-com-um-index), um dos dois (`ORM310`). Sem nenhum é `ORM175`.

O banco ordena os elementos de cada pai. Onde a coleção é grande, um índice sobre a referência e os membros do `order` pode atender tanto ao filtro quanto à ordenação; o Goodb não o cria.

### List com um index

`index` nomeia um membro do elemento que guarda a posição dele. `start` diz a primeira posição de um dono; é 0 quando não escrito.

<!-- example:name indexed_invoice -->
```goql
entity Invoice {
  id: Long @primary
  lines: List<InvoiceLine>(index: position)
  notes: List<Note>(index: seq, start: 1)
}

entity InvoiceLine { id: Long @primary @generated; invoice: Invoice; position: Int; description: String }

entity Note { id: Long @primary @generated; invoice: Invoice; seq: Short; text: String }
```

Uma leitura ordena os elementos pelo membro, em ordem ascendente, e depois pela chave primária.

**O membro** é declarado no elemento, ou herdado por ele; nunca é criado. É um `Short`, `Int` ou `Long` obrigatório, que não faz parte da chave primária, sem `@default`, `@generated` nem `@concurrency` (`ORM311`). `@column`, constraints e as demais annotations funcionam nele como em qualquer membro.

**Um `insert` do elemento que omite o membro recebe a próxima posição**: a maior do dono mais 1, ou `start` para a primeira. A própria instrução a calcula, nos dois bancos, então nada é lido antes:

```sql
INSERT INTO "billing"."invoice_line" ("invoice_id", "description", "position")
VALUES ($1, $2, COALESCE((SELECT max("position") + 1 FROM "billing"."invoice_line" WHERE "invoice_id" = $1), 0))
```

<!-- example:uses indexed_invoice -->
```goql
mutation add_line(invoice: Long, description: String) {
  insert InvoiceLine l { l.invoice.id = invoice; l.description = description }
  returning l.position
}
```

- Um `insert` que atribui a posição grava esse valor; não precisa de `overwrite`.
- Em um upsert, só a linha inserida recebe uma posição. O bloco `update` mantém a armazenada, a menos que a atribua. Um alvo de conflito que inclui a posição, em um `insert` que a omite, não faz build (`ORM314`).
- Onde a referência ao dono é opcional, os elementos sem dono formam uma lista própria.
- O start precisa ser um número inteiro que o tipo do membro comporte (`ORM312`). Uma constraint do membro que o recuse é descoberta pelo banco.

**Nada mais mantém as posições.** Um buraco continua sendo um buraco, e um `delete` ou um `update` de um elemento não muda nenhum outro. Para abrir espaço, desloque você mesmo os elementos posteriores:

<!-- example:uses indexed_invoice -->
```goql
mutation open_room(invoice: Long, at: Int) {
  update InvoiceLine l
  where l.invoice.id == invoice && l.position >= at
  set { l.position = l.position + 1 }
}
```

Uma posição não precisa ser única, e o Goodb não pede nem cria um `@unique`. Onde você declarar `unique(invoice, position)`, a instrução acima pode falhar nos dois bancos, que verificam a constraint linha por linha.

**Dois inserts ao mesmo tempo podem obter a mesma posição** no PostgreSQL: no nível de isolamento padrão, nenhum enxerga a linha do outro. As duas linhas são mantidas, e a chave primária decide qual vem primeiro. Onde isso importa, atualize o dono primeiro, na mesma transação, para que o segundo insert espere pelo primeiro:

<!-- example:goql
entity Invoice {
  id: Long @primary;
  changed_at: DateTime?;
}
-->
```goql
# With a member 'changed_at: DateTime?' in Invoice.
mutation touch_invoice(id: Long) {
  update Invoice i
  where i.id == id
  set { i.changed_at = std::now() }
}
```

```csharp
await using var transaction = await session.BeginTransactionAsync();
await session.TouchInvoice(invoiceId);
await session.AddLine(invoiceId, "Consulting");
await transaction.CommitAsync();
```

Com um `unique(invoice, position)`, o segundo insert falha. O SQLite executa um escritor por vez, então isso não ocorre.

**Um membro, uma lista.** Um insert precisa saber qual valor gravar, então `ORM313` recusa um list com `index` cujo elemento não tenha uma única referência simples ao dono (diga qual com [`owner`](#owner)), e dois lists que preencham um mesmo membro de um elemento através de duas referências ou com dois starts.

**Limites.** Além do maior valor do tipo, o PostgreSQL recusa o insert. O SQLite não prende nenhuma coluna a um intervalo: um `Short` ou um `Int` é armazenado e falha quando é lido, como outros valores calculados. Não há acesso por posição, como `lines[2]`.

### Map

Um `Map<K, V>` é consultado pelo membro que `key` nomeia, e é um `IReadOnlyDictionary<K, …>` no resultado:

<!-- example:uses invoice_collections -->
```goql
query invoice_discounts(id: Long) {
  from i in Invoice
  where i.id == id
  select i { discounts: { amount } }
}
```

`invoice.Discounts["SPRING"].Amount` lê um. Um shape que deixa `code` de fora, como aqui, o tem como chave e não no elemento.

- O membro é um membro de valor obrigatório do elemento cujo tipo é `K`; um scalar customizado conta como sua base (`ORM178`). `K` é qualquer tipo que uma chave primária aceita: todo tipo de valor exceto `Bytes`, `Json` e `JsonText` (`ORM180`).
- Um dono não pode ter dois elementos sob uma mesma chave, então uma chave primária ou uma constraint unique do elemento precisa ser formada pelo membro, pela referência ao dono, ou por ambos (`ORM179`, que mostra o `unique` a escrever). O que conta são as colunas: uma que uma referência composta compartilha é uma coluna daquela referência.
- Textos são comparados pelo .NET por ordinal. A ordem em que um dicionário é enumerado não é especificada.
- Um banco que não foi criado a partir do schema pode não ter a constraint. Duas linhas com a mesma chave fazem então a leitura lançar `ArgumentException`.
- Um `Map` sem `key` é `ORM177`.

### Bag

Através de uma referência, uma linha não pode estar duas vezes em uma coleção, então um `Bag<T>` contém o que um `Set<T>` contém. É uma lista sem ordem: não compara nada e não pede chave.

## Coleções de valores

Uma coleção cujo elemento é um valor, e não uma entidade, é **uma coluna da tabela do dono**:

```goql
entity Product {
  id: Long @primary
  tags: Set<String>
  images: List<String> @column("image_urls")
  titles: Map<String, String>
}
```

| | PostgreSQL | SQLite | No C# |
| --- | --- | --- | --- |
| `Set<V>` | array (`text[]`) | texto JSON | `IReadOnlySet<V>`, comparado por valor (textos por ordinal) |
| `List<V>`, `Bag<V>` | array | texto JSON | `IReadOnlyList<V>`, na ordem do array |
| `Map<K, V>` | `jsonb` | texto JSON | `IReadOnlyDictionary<K, V>` |

O membro está na entidade e em todo shape que o pede. A coluna é `NOT NULL` e o default dela no banco é a coleção vazia, então adicionar o membro a uma tabela com linhas não exige valor.

**A ordem de um `Map`.** A ordem das entradas não é mantida: o PostgreSQL as dá na ordem própria do `jsonb`, o SQLite na ordem em que foram inseridas. Não dependa de nenhuma; ordene as entradas no C# onde a ordem importa.

**Tipos.** Um elemento ou um valor de um `Map` é um `String`, `Char`, `Byte`, `Short`, `Int`, `Long`, `Decimal`, `Bool`, `Uuid`, `DateTime`, `LocalDateTime`, `Date` ou `Time`, um alias de um deles, ou um scalar sem constraints sobre um deles. A chave de um `Map` é qualquer um desses exceto `Decimal`, porque `1.5` e `1.50` são uma chave no C# e duas no JSON. `Float`, `Double`, `Bytes`, `Json` e `JsonText` são recusados (`ORM330`).

**O que uma coluna não consegue dizer.** Nenhum dos bancos verifica os itens de uma coluna. Por isso um scalar com constraints não é um elemento (`ORM331`), e o membro não aceita `@primary`, `@unique`, `@concurrency`, `@generated`, `@default` nem constraint (`ORM332`); `@column` funciona. Um elemento ou coleção opcional ainda não existe (`ORM333`), e tampouco as opções `key`, `order`, `index` e `owner`, que não dizem nada sobre valores (`ORM300`); as de uma [tabela própria](#coleções-com-tabela-própria) são escritas com `table`.

**Quando não usar uma.** Use uma entidade com tabela própria quando:

- a coleção pode crescer muito: cada mudança grava a coluna inteira de novo, e o SQLite a lê inteira para pesquisar nela;
- um item referencia uma linha: não há chave estrangeira;
- um item tem uma regra, como um comprimento, um intervalo ou ser único entre as linhas: não há constraint;
- você precisa ordenar, agrupar ou fazer join pelos itens.

**Textos.** O PostgreSQL recusa um texto com `\u0000`, aqui como em uma coluna própria. Em uma coleção de valores, metade de um par substituto (surrogate pair) falha nos dois bancos; em uma coluna própria, o SQLite armazena U+FFFD no lugar.

### Lidas de uma entidade

Valores que têm uma tabela própria, como uma entidade, também são uma coleção de valores do dono. `from:` nomeia a entidade, e `value:`, o membro dela que é o valor:

```goql
entity Product {
  id: Long @primary
  emails: Set<String>(from: Contact, value: address)
  history: List<String>(from: Contact, value: address, order: [position])
  titles: Map<String, String>(from: ProductTitle, key: locale, value: text)
}

entity Contact { id: Long @primary; product: Product; address: String; position: Int }

entity ProductTitle { id: Long @primary; product: Product; locale: String; text: String; rules { unique(product, locale) } }
```

- A tabela é a da entidade. O produto **não tem coluna** para a coleção, e adicionar ou remover um membro desses não muda nada no banco, então nenhuma migration é escrita para ele.
- A coleção **apenas lê**. Uma instrução que a grava não faz build (`ORM408`): em vez disso, faça insert, update e delete das linhas da entidade.
- Os nomes entre parênteses são membros da entidade, sem aspas. `value:` é um membro de valor obrigatório do tipo que a coleção declara (`ORM407`). `owner:` existe quando a entidade tem várias referências de volta, como em uma [coleção de entidades](#owner).
- Um `Set` elimina repetições no banco. Um `Bag` e um `List` as mantêm.
- Um `List` aceita `order:` ou `index:`, e um `Map` aceita `key:`, com as regras que eles têm para [entidades](#coleções): a chave é única para cada dono (`ORM179`).
- No C#, os tipos são os da tabela acima, vazios quando não há linha, nunca null.

## Coleções com tabela própria

`table:` dá a uma coleção de valores uma tabela que a coleção declara, com uma linha por item. Um `record` diz os membros de um item que é mais de um valor:

<!-- example:name customer_tables -->
```goql
record Address {
  street: String @max_length(40)
  number: Int
  zip: String? @column("zip_code")
}

entity Customer {
  id: Long @primary
  titles: Map<String, String>(table: "customer_titles", owner: "cust_ref", key: "locale", value: "text")
  addresses: List<Address>(table: "customer_addresses", index: "seq")
}
```

Entre os parênteses, um nome **entre aspas** é um nome no banco, e um nome sem aspas é um membro de uma entidade. Com `table:`, todos estão entre aspas.

| Opção | Nomeia | Para | Padrão |
| --- | --- | --- | --- |
| `table` | a tabela | todas | obrigatória |
| `schema` | o schema dela no banco | todas | o do módulo |
| `owner` | a coluna da chave do dono | todas, quando a chave tem uma coluna | `<owner>_id`, uma para cada coluna da chave |
| `key` | a coluna da chave | `Map` | `key` |
| `index` | a coluna da posição | `List` | `position` |
| `value` | a coluna do valor | valores | `value` |

A chave primária da tabela é o dono e depois a chave (`Map`), a posição (`List`) ou o valor (`Set`). Um `Bag` não tem nada que distinga dois itens iguais, então não aceita tabela (`ORM411`). A chave estrangeira para o dono é `ON DELETE CASCADE`: excluir o dono exclui os itens. No SQLite, que não tem schemas, a tabela é nomeada só por `table`.

**Itens.** Um item é um valor que uma [coleção de valores](#coleções-de-valores) aceita, ou um `record` em um `List` ou um `Map`. Um scalar com constraints é recusado (`ORM331`), uma entidade ainda não está disponível ali (`ORM412`), e o dono precisa de uma chave primária (`ORM415`). A referência de um item ao dono tem o nome do dono, então não pode ser o nome que a chave, a posição, o valor ou um membro do `record` tem (`ORM416`): uma entidade `Position` não pode ter um `List` com tabela.

**Nomes gerados.** A classe que cria a tabela é nomeada a partir do dono e do membro (`Product_tagsTableBinding`). Duas que seriam geradas com o mesmo nome, como `Product.tags_old` e `Product_tags.old`, ou membros que diferem só em maiúsculas e minúsculas, são recusadas (`ORM548`): renomeie uma.

**`record`.** Um record pertence ao seu módulo, em todos os arquivos dele, e o nome é único nele (`ORM131`), e não é o de um tipo de valor. `record Name extending Trait, … { … }` recebe os membros de um `trait` do mesmo arquivo, como uma entidade. Um membro é um valor (um tipo de valor, um scalar ou um alias), ou uma referência a uma entidade com chave composta (resolvida no módulo dela em todos os arquivos, depois no projeto, com `module.Name` onde for preciso, `ORM043`), que é essa chave; ele aceita as annotations de valores que as de uma entidade aceitam (`@column`, `@max_length`, `@check`, `?`), e não `@primary`, `@unique`, `@generated`, `@concurrency`, `@default`, outra referência, uma coleção ou outro `record` (`ORM413`). No C#, é um `sealed partial record` (`public`, ou como `GoodbAccessibility` disser) com um construtor na ordem dos membros. Uma mutation o recebe como [parâmetro](mutations.md#records-como-parâmetros).

Como item de uma coleção com `table:`, um record guarda apenas valores, no máximo 63, e não serve para um `Set` (`ORM414`). `@column` e as constraints se aplicam ali, onde ele é armazenado. Um membro `JsonText` é mantido como está escrito e nunca é comparado, então um item que tem um não é removido com `-=` nem procurado com `Contains`.

**Leitura.** Como uma coleção de entidades, ela não é um membro da classe da entidade: um shape a pede, como em `select c { id; titles; addresses }`, e ela vem na mesma ida ao banco. Um `List` vem na ordem das posições. Um `List` ou `Map` de um `record` também aceita um shape dos membros, `addresses: { street; zip }`. [Gravar e pesquisar](advanced-units.md#coleções-com-tabela-própria) funcionam como para uma coluna.

**As colunas que a tabela tem para si.** Um item de um `record` é lido com os membros dele e com dois ou três nomes que a tabela acrescenta, que uma query usa onde quer que possa citar um membro do item (`any`, `all`, `count` e um shape dos itens):

| Nome | O que é | Em |
| --- | --- | --- |
| `position` | a posição em um `List`, não importa como `index:` chame a coluna | `List` |
| `key` | a chave, não importa como `key:` chame a coluna | `Map` |
| a entidade dona, em lower camel case (`customer`) | a referência de volta ao dono, com `.id` ou os membros da chave dele | todas |

<!-- example:uses customer_tables -->
```goql
query customers_first_street(street: String) {
  from c in Customer
  where any(from x in c.addresses where x.position == 0 && x.street == street)
  select c { id; addresses: { street; position; customer: { id } } }
}
```

`position` é uma **ordem**, não um índice a partir de 0: `-=` deixa buracos, então o primeiro item de um list não precisa estar em 0. Uma mutation não grava nenhum desses nomes. Uma coleção de valores simples não tem membro para citar: `x` é o próprio valor.

**Entre módulos.** Uma coleção que uma entidade herda de uma entidade abstrata de outro módulo fica no módulo da herdeira. Um `record` é usado pelas coleções de todos os arquivos do seu módulo, e uma unit de outro módulo o recebe como parâmetro, escrito com o módulo dele (`List<freight_base.Mark>`) onde o nome sozinho poderia significar outra coisa. Uma [entidade externa](../../guides/existing-databases.md) não aceita coleção com `table:` (`ORM410`), já que o Goodb não cria nada para ela: declare aquela tabela como uma entidade externa própria.

**Junto com tipos de coluna e tipos em C#.** Um scalar com `@csharp` (`ORM396`) ou `@postgres::column_type` (`ORM393`) não é elemento nem chave de uma coleção dessas; os membros de um `record` aceitam os dois, e a chave do dono também pode.

**Sob uma policy.** Quando o dono tem uma [policy](schema-basics.md#valores-de-sessão-e-policies), cada uma das tabelas de coleção dele tem a sua própria, `<table>_policy`, que alcança uma linha apenas onde a linha do dono está, para leituras e escritas. Assim, um SQL seu não alcança os itens de um dono que a sessão não enxerga. As migrations a escrevem junto com a policy do dono. Uma role sujeita às policies precisa de `GRANT`s nessas tabelas, como na do dono. No SQLite, que não isola, uma `policy` do dono recusa essas tabelas como recusa a do dono.

Uma entidade com uma policy para um único comando (`for:`) não aceita coleção com `table:` (`ORM552`): uma role que só pode ler os donos poderia gravar os itens deles. Mantenha a coleção em uma coluna (sem `table:`), declare os itens como uma entidade com policies próprias, ou remova o `for:` (o que dá àquela role todos os comandos).
