# Bancos de dados existentes

Um schema pode ser escrito sobre um banco de dados que já tem as suas tabelas, com nomes que você não pode mudar. Este guia diz como informar
os nomes, como entregar o banco às migrations e o que ainda não é possível.

## Nomes

Sem dizer nada, um módulo é um schema do banco, uma entidade é uma tabela e um membro é uma coluna, cada um com o `snake_case`
do seu nome em GoodbQL.

```goql
module shelf

@table("tbl_writers")
entity Writer {
  id: Int @primary @column("writer_pk")
  name: String @column("full_name")
  works: Set<Work>
}

@table("tbl_works")
entity Work {
  id: Int @primary
  title: String
  writer: Writer @column("author_ref")
}
```

| O quê | Como | Sem isso |
| --- | --- | --- |
| Tabela | `@table("…")` antes da entidade | O nome da entidade |
| Coluna de um valor | `@column("…")` depois do tipo | O nome do membro |
| Coluna de uma referência | `@column("…")` depois do tipo | `<reference>_id` |
| Constraint | `name: "…"` na annotation dela | Derivado da tabela e das colunas |
| Chave estrangeira de uma referência | `@foreign_key(name: "…")` depois do tipo | `<table>_<column>_fkey` |

Um nome dado assim é usado exatamente como escrito, em toda instrução. Os nomes em C# não mudam: `Work.Writer` (um `WriterKey`) acima lê
`author_ref`. No PostgreSQL, a tabela fica no schema do seu módulo (`"shelf"."tbl_works"`). O SQLite não tem schemas: ali a
tabela é `"tbl_works"`, e uma entidade sem `@table` é `"shelf.work"`
([nomes de tabela no SQLite](custom-types-and-database-features.md#nomes-de-tabela-no-sqlite)).

### Schemas

O schema do PostgreSQL também pode ser nomeado, para o módulo ou para uma tabela:

```goql
module sales @schema("public")

@table("tb_customers", schema: "legacy")
entity Customer {
  id: Int @primary
  orders: Set<Order>
}

@table("tb_orders")
entity Order {
  id: Int @primary
  customer: Customer
}

entity Note {
  id: Int @primary
}
```

| Entidade | PostgreSQL | SQLite |
| --- | --- | --- |
| `Customer` | `"legacy"."tb_customers"` | `"tb_customers"` |
| `Order` | `"public"."tb_orders"` | `"tb_orders"` |
| `Note` | `"public"."note"` | `"public.note"` |

- `@table("t")` é a tabela, no schema do módulo; `schema:` nomeia outro, e pode ser escrito sozinho.
- O namespace C# continua vindo do nome do módulo, aqui `Sales`.
- Referências funcionam entre schemas, chaves estrangeiras incluídas.
- Cada arquivo do módulo que declara entidades precisa escrever o mesmo `@schema("…")` depois do nome do módulo (`ORM100`). Um arquivo só de
  queries e mutations pode omiti-lo.
- Duas entidades que chegam à mesma tabela em qualquer um dos bancos são um erro de build (`ORM013`): nomes em duas partes que diferem só
  no schema são uma única tabela no SQLite. Um projeto que
  [roda só no PostgreSQL](custom-types-and-database-features.md#um-schema-que-roda-só-no-postgresql) diz isso em
  `<GoodbDatabases>` e mantém os dois.

## O que precisa encaixar

O Goodb não lê o banco para conferi-lo com o schema, então isto é seu para conferir:

- **Membros.** Declare um membro para cada coluna que você lê ou grava. As outras colunas não são tocadas, e recebem no insert o que o
  banco lhes dá.
- **`NULL`.** Uma coluna que pode conter `NULL` precisa de um membro marcado com `?`. Ler um `NULL` em qualquer outro membro falha.
- **Chaves.** Marque com `@generated` uma chave que o banco gera (`serial`, `GENERATED ALWAYS` ou `BY DEFAULT AS IDENTITY`), e um
  insert a omite. Qualquer outra chave é atribuída pelo insert. Uma importação que grava as próprias chaves
  diz `overwrite`, e depois, no PostgreSQL, avança a sequence:
  `SELECT setval(pg_get_serial_sequence('"schema"."table"', 'id'), (SELECT max("id") FROM "schema"."table"));`.
- **Defaults e versões.** Um insert deixa um `@default` para o `DEFAULT` da tabela, que
  [precisa tê-lo](#defaults-que-a-tabela-precisa-ter). O próprio Goodb grava um `@default(session.x)` e conta um membro
  `@concurrency`, e nenhum dos dois precisa de nada da tabela.
- **Tipos.** Use o tipo GoodbQL cujo tipo de coluna é o do banco. Os tipos que o Goodb cria estão nos
  [fundamentos do schema](schema-basics.md); no SQLite, leia [os formatos](#formatos-do-sqlite) abaixo.
- **Outros tipos de coluna.** No PostgreSQL, uma coluna de outro tipo é dita com
  [`@postgres::column_type`](custom-types-and-database-features.md#tipos-de-coluna): um `Uuid` guardado em texto é
  `id: Uuid @primary @postgres::column_type("varchar(36)")`, e os valores dele precisam estar em minúsculas. O baseline não
  confere isso. Quando os valores estiverem íntegros, remover a annotation gera uma migration que transforma a coluna em `uuid`, junto com as
  colunas que a referenciam.

## Referências

Uma referência simples contém a chave do alvo, em uma coluna para cada membro dessa chave, e não precisa de chave estrangeira no
banco para ser consultada: filtros, shapes e coleções fazem join pelas colunas. Com uma chave de um membro, declare a referência com o tipo do alvo e nomeie a coluna:

<!-- example:goql
entity Writer {
  id: Int @primary;
}
-->
<!-- example:wrap
entity Work {
  id: Int @primary;
  /* block */
}
-->
```goql
writer: Writer @column("author_ref")
```

Uma chave estrangeira que o banco tem com outro nome o mantém quando a referência diz isso:

<!-- example:goql
entity Student {
  id: Int @primary
}

entity Room {
  id: Int @primary
  tenant_id: Int
  code: String

  rules {
    unique(tenant_id, code)
  }
}
-->
```goql
entity Booking {
  id: Int @primary
  tenant_id: Int
  student: Student @foreign_key(name: "fk_booking_student") @when_deleted(delete)
  room: Room by (tenant_id shared, code) @foreign_key(name: "fk_booking_room")
}
```

Migrations, `baseline` e `status` encontram uma chave estrangeira pelas colunas e pelo alvo, seja qual for o nome dela, então nada falha
sem a annotation. Mas uma migration que muda a regra de exclusão cria a chave de novo, e então ela passa a ter o nome do
schema: sem `@foreign_key`, o derivado.

- **PostgreSQL.** Um nome que é dado, mudado ou removido depois renomeia a chave. `baseline`, `status` e `apply` apontam uma
  chave cujo nome não é o que `@foreign_key` dá, com o `ALTER TABLE … RENAME CONSTRAINT` que a corrige.
- **SQLite** não renomeia constraint. O novo nome é gravado na próxima vez que a tabela for gravada de novo, e até lá o `status`
  não diz nada sobre isso. Um script que descarta a referência nesse meio-tempo para, já que só conhece o nome novo; o `apply`
  encontra a chave.

Uma coleção (`works: Set<Work>`) não tem coluna própria: ela é o outro lado da referência em `Work`.

`EnsureCreated` cria os schemas e as tabelas que faltam e deixa como está uma tabela que existe, sem adicionar
constraints a ela, a não ser os [índices](types-and-constraints.md#índices) que faltam. Uma role que não pode criar schemas pode usar `public`. Qualquer outro schema que o módulo nomeie precisa do
direito de criar schemas no banco, mesmo quando o schema já existe: o PostgreSQL o pede antes de olhar.

## Tabelas de outro projeto

Uma tabela que pertence a outro projeto, ou que ninguém aqui altera, é uma
[`external entity`](custom-types-and-database-features.md#entidades-externas): ela é mapeada como qualquer outra, o `EnsureCreated` e as migrations nunca
a criam, alteram ou descartam, e `apply`, `status` e `baseline` conferem que as colunas declaradas estão lá
([`ORM436`](migrations.md#entidades-externas)). Uma view é uma
[`external view`](custom-types-and-database-features.md#views-externas), que é lida e nunca gravada.

### Assumindo uma tabela com row level security

Uma tabela foi criada à mão, com uma policy que a aplicação escreveu. Primeiro ela é usada como entidade externa, que não aceita
policy, e o row level security fica como o dono o deixou:

```sql
CREATE TABLE app.brand (tenant_id uuid NOT NULL, id uuid NOT NULL, color text NOT NULL, PRIMARY KEY (tenant_id, id));
ALTER TABLE app.brand ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON app.brand USING (tenant_id = current_setting('app.tenant_id')::uuid);
```

```goql
module app

@table("brand")
external entity Brand { tenant_id: Uuid; id: Uuid; color: String; rules { primary(tenant_id, id) } }
```

**1. Declare a entidade como sua, com a policy dela.** Tire o `external`:

```goql
module app

session tenant_id: Uuid @setting("app.tenant_id")

@table("brand")
entity Brand {
  tenant_id: Uuid
  id: Uuid
  color: String

  rules {
    primary(tenant_id, id)
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

**2. Execute `goodb migration create`.** `adopt` diz que a tabela está lá, e não cria nada nela. A policy é outra
instrução, que a cria:

<!-- example:goml
create module app;

external @table("brand") entity Brand {
  tenant_id: Uuid;
  id: Uuid;
  color: String;

  rules {
    primary(tenant_id, id);
  }
}
-->
```goml
module app

create session tenant_id: Uuid @setting("app.tenant_id")

adopt @table("brand") entity Brand {
  tenant_id: Uuid
  id: Uuid
  color: String

  rules {
    primary(tenant_id, id)
  }
}

alter entity Brand {
  add postgres::policy(tenant_id == session.tenant_id)
}
```

**3. Descarte a policy anterior no mesmo arquivo.** O PostgreSQL une policies permissivas com `OR`, então uma que permanece amplia
a nova, e o programa recusa uma role à qual ela se aplica. Adicione no fim:

```goml
postgres::sql { DROP POLICY tenant_isolation ON app.brand; }
```

**4. Aplique.** A nova policy chega e a antiga sai em uma única transação, então nenhuma outra conexão vê a tabela sem
uma delas. O `goodb migration apply` cita, como warning, cada policy permissiva que sobra em uma tabela com uma policy do
schema, e o `status` também.

Quando a tabela **já tem a policy do Goodb**, como uma que outro projeto do Goodb criou, o `alter` falha, porque o
nome está em uso, e nada é aplicado. Tire o `alter` e escreva a policy no bloco `rules` do `adopt`:
`adopt @table("brand") entity Brand { … rules { primary(tenant_id, id); postgres::policy(tenant_id == session.tenant_id) } }` diz que ela está lá.

Uma `policy`, que é para todos os bancos, não é sustentada pelo SQLite: o `alter` é recusado ali (`ORM243`), como qualquer migration que
traz uma. `postgres::policy` roda ali sem o isolamento.

Quando um `adopt` **diz uma policy que a tabela não tem**, como em um arquivo que já foi aplicado, nada a cria.
O `apply` avisa, o `status` responde `Diverged` (`ORM554`) e o programa se recusa a rodar sobre a tabela. Todos eles citam o
comando cujo script tem as instruções, em comentários:

```bash
goodb migration script --provider postgres --from 2 --to 2
```

Execute as três instruções da policy, `ALTER TABLE`, `CREATE POLICY` e `COMMENT ON POLICY`, tirando-as dos comentários. O
comentário na policy é como o Goodb a reconhece como a do schema.

### Assumindo um índice

Um índice que o banco tem, e que o schema declara depois que o histórico começou, é escrito pelo `create` como
`add index(…)`. Escreva `adopt` no lugar de `add`: o `apply` confere que o índice é aquele e não executa nada
([adotando um índice](migrations.md#adotando-um-índice)). `baseline` é só para um banco sem histórico.

### Assumindo uma coluna calculada

Uma coluna que é `GENERATED ALWAYS AS (…) STORED` no banco é um
[membro calculado com `@stored`](types-and-constraints.md#um-membro-calculado-que-a-tabela-guarda), com o mesmo cálculo em GoodbQL e
`@column("…")` onde o nome é outro. O `baseline` compara o que ela calcula. Com um histórico já começado, escreva `adopt` no lugar do
`add` do `create` ([em migrations](migrations.md#membros-calculados-que-a-tabela-guarda)). Uma que é `VIRTUAL` não é assumida: deixe-a fora
do schema, ou faça dela `STORED`.

## Migrations: o baseline

Uma primeira migration cria todas as tabelas. Em um banco que já as tem, registre-a como aplicada em vez de executá-la.

Escreva a primeira migration com a ferramenta e depois registre-a ([a ferramenta](migrations.md) lê o schema do seu projeto):

```bash
goodb migration create --name init
goodb migration baseline --connection "Host=…;Database=…"
```

O baseline grava apenas o histórico: `"goodb"."migration_history"` no PostgreSQL, `goodb_migration_history` no SQLite.
`--through <n>` registra as migrations até esse número; sem ele, a primeira.

- Ele **recusa** (`ORM250`), sem mudar nada, quando o histórico já tem uma migration, ou quando uma tabela ou uma coluna que
  essas migrations dão não está no banco. A mensagem cita cada uma. Os nomes são comparados exatamente, inclusive maiúsculas e minúsculas, e uma
  view não é uma tabela.
- Ele **lista**, sem recusar, cada constraint das migrations registradas que falta no banco — chaves primárias,
  `@unique`, checks (`@check`, `@one_of`, `@length`, `@min`, …, `@postgres::check`, `@sqlite::check`) e chaves estrangeiras
  (com ou sem `@when_deleted`, tabelas de coleção incluídas) — junto com a instrução `ALTER TABLE … ADD CONSTRAINT`
  do PostgreSQL ou as instruções de reconstrução de tabela do SQLite que a adicionam. Chaves primárias e `@unique` são comparadas pelas suas colunas
  em ordem, e chaves estrangeiras pelas colunas locais, tabela alvo e colunas alvo, então uma que casa com outro
  nome não é informada como ausente. No PostgreSQL, uma chave primária ou um `@unique` que o banco tem como `DEFERRABLE`,
  seja qual for o seu `INITIALLY`, é listado com elas como outra constraint, pois o `on conflict` não o aceita. Checks são comparados
  só pelo nome (o texto deles nunca é comparado, e um check ausente
  anota como fixar um existente com `name:`, ou [como renomeá-lo](#um-check-que-tem-outro-nome)). O `status` informa cada constraint ausente como `Diverged` (`ORM645`) e
  o `apply` avisa sobre ela até o banco tê-la; no PostgreSQL, uma constraint que existe como `NOT VALID` é um warning
  com `ALTER TABLE … VALIDATE CONSTRAINT`. Nenhuma migration posterior cria as constraints de baseline ausentes. Uma migration posterior
  que renomeie ou remova um `check`, um `unique` ou uma chave o procura pelo nome (um `unique` ou uma chave também pelas colunas),
  e falha quando não encontra nenhum.
- Ele **lista** também, sem recusar, cada tabela que a policy da sua entidade não protege: a policy falta, não é
  a do schema, ou o row level security está desligado. O programa se recusa a rodar sobre uma tabela dessas. Execute as instruções
  daquela policy que o `goodb migration script` dá, depois de descartar uma com o mesmo nome, se houver. Ele também cita as outras
  policies permissivas da tabela, que ampliam a do schema, com as roles a que se destinam. Se alguma delas
  se aplica à role do programa é o que o programa pergunta, quando começa a usar a tabela. Veja
  [uma tabela cuja policy é de uma role](#uma-tabela-cuja-policy-é-de-uma-role) e [multi-tenancy](multi-tenancy.md#migrations).
- Ele **lista** também, sem recusar, cada índice das migrations registradas que não está no banco, ou é outro,
  com o que difere e a instrução que o cria. O `status` continua dizendo isso (`ORM574`) até o banco tê-lo. A
  condição de um índice parcial também é comparada, e uma que difere é listada com as duas
  ([o que é](migrations.md#o-que-é-comparado-em-um-índice)); o `status` continua avisando sobre ela.
- Ele **lista** também, sem recusar, cada chave estrangeira cuja regra `ON DELETE`, momento de verificação ou chave referenciada
  difere do schema, com o que executar. No PostgreSQL, é uma instrução `ALTER TABLE` com o nome que a chave
  tem naquele banco. No SQLite, é como reconstruir a tabela: execute `PRAGMA foreign_keys = OFF` antes do `BEGIN`,
  reconstrua dentro da transação com a cláusula impressa, execute `PRAGMA foreign_key_check`, `COMMIT`, e execute
  `PRAGMA foreign_keys = ON` depois do `COMMIT`. Onde só o momento difere, a chave é alterada e mantém tudo o mais que
  diz. Uma que é criada de novo mantém a regra `ON DELETE` e o momento que o schema não declara, e a mensagem
  diz o que mais ela perderia, como um `ON UPDATE`, e quais colunas uma exclusão deixa de definir como null. O `status` informa
  a diferença como `Diverged` (`ORM598`), com as mesmas instruções, até o banco casar (uma chave estrangeira que
  falta por completo é informada como `ORM645`, acima).
- **O que o banco diz de uma chave estrangeira e o schema não** é no máximo uma observação do `baseline` e do `status`,
  e nunca uma falha: `ON DELETE CASCADE`, `SET NULL` ou `RESTRICT` sem `@when_deleted`, e
  `DEFERRABLE INITIALLY DEFERRED` sem `@checked_at(commit)`. (`DEFERRABLE INITIALLY IMMEDIATE` é verificada a cada
  instrução, como uma chave que não é deferrable.) Uma migration posterior pode declará-la, ou substituí-la, e nenhuma linha se perde:
  - No PostgreSQL, uma que muda só o momento mantém uma regra `ON DELETE` que apenas o banco tem. Uma que
    muda `@when_deleted` cria a chave de novo como o schema a declara.
  - No SQLite, a tabela é reconstruída, e isso é recusado com `ORM249` quando perderia algo que só o
    banco tem e a migration não substitui. Assim, `@when_deleted` não pode ser adicionado sozinho a uma chave que o banco
    adia, nem `@checked_at` pode ser adicionado ou retirado de uma com uma regra `ON DELETE` que o schema não declara.
    Declare os dois na mesma migration, como em `alter team: Team @when_deleted(delete) @checked_at(commit)`.
- **Linhas e depois um `alter`, no PostgreSQL.** Onde nenhuma entidade do schema tem `@checked_at(commit)`, o Goodb não
  sabe que uma chave do banco é adiada. Uma migration que grava linhas de uma tabela dessas com uma instrução de dados e
  altera a tabela depois é então recusada com `55006` (`pending trigger events`). Declare `@checked_at(commit)` na
  referência em uma migration anterior, ou escreva `postgres::sql { SET CONSTRAINTS ALL IMMEDIATE; }` entre as duas.
- Ele lista cada [default que a tabela não tem ou tem diferente](#defaults-que-a-tabela-precisa-ter).
- Ele **não compara** tipos ou nulabilidade das colunas, o texto da expressão de uma check constraint, nem
  constraints extras presentes só no banco.
- Linhas não são lidas, e `sql` e instruções de dados dos arquivos registrados não são executados.

Depois dele, `status` e `apply` seguem a partir da próxima migration.

### Uma tabela cuja policy é de uma role

A aplicação escreveu a policy, e só para a sua própria role:

```sql
CREATE TABLE app.note (id uuid NOT NULL PRIMARY KEY, tenant_id uuid NOT NULL, body text NOT NULL);
ALTER TABLE app.note ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant ON app.note TO app USING (tenant_id = current_setting('app.tenant_id')::uuid);
```

Escreva a entidade com a policy **sem `to:`**:

```goql
module app

session tenant_id: Uuid

entity Note {
  id: Uuid @primary
  tenant_id: Uuid
  body: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

O `baseline` registra a primeira migration, diz que a tabela não é protegida por `note_policy` e cita `"tenant" for "app"`.
O `status` fica então `Diverged` (`ORM554`), e o programa recusa a tabela. O banco continua prendendo a role `app` à policy
de antes.

**Troque as duas policies em uma única transação**, como o dono da tabela, para que nenhuma conexão a veja sem uma delas. As
três instruções depois do `DROP` são as de `goodb migration script --provider postgres --from 1 --to 1`:

```sql
BEGIN;
DROP POLICY tenant ON app.note;
ALTER TABLE "app"."note" ENABLE ROW LEVEL SECURITY;
CREATE POLICY "note_policy" ON "app"."note" USING ("tenant_id" = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid)) WITH CHECK ("tenant_id" = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid));
COMMENT ON POLICY "note_policy" ON "app"."note" IS 'goodb: "tenant_id" = (SELECT NULLIF(current_setting(''app.tenant_id'', true), '''')::uuid)';
COMMIT;
```

O `status --strict` diz então `State: UpToDate` e termina com 0. Uma sessão da role `app` lê as linhas do seu tenant, as
mesmas de antes, e o programa aceita a tabela.

**Por que ela é para todas as roles.** Uma policy com `to:` acrescenta linhas para a sua role. Só com uma dessas, qualquer
outra role com um grant não lê nenhuma linha, e nada diz isso, então uma entidade precisa de uma policy sem `to:`
(`ORM521`). Ela diz quais linhas uma sessão tem, seja quem for que conecta. O que muda é para as outras roles: uma que tem
`SELECT` na tabela não lia nada antes, e agora lê as linhas do tenant que ela define. Veja os grants da tabela antes da
troca. Uma role que precisa de mais que o seu tenant tem
[uma policy com `to:` ao lado](multi-tenancy.md#uma-role-que-atende-todos-os-tenants).

Onde a policy de antes lê outra configuração, dê o nome dela: `session tenant_id: Uuid @setting("my.tenant")`.

### Um check que tem outro nome

O PostgreSQL nomeia um check sem nome como `orders_status_check`, onde o Goodb procura `orders_status_oneof`. `name:` no
schema mantém o nome do banco, mas um check de um scalar está em toda tabela que o usa, e cada um tem outro nome:

<!-- example:goql
module app
-->
```goql
scalar Status extending String @one_of("Open", "Closed")

@table("orders")
entity Order {
  id: Uuid @primary
  status: Status
}

@table("invoices")
entity Invoice {
  id: Uuid @primary
  status: Status
}
```

Onde o banco tem, sobre a mesma coluna, um check que nenhuma declaração nomeia, o `ORM645` dá a instrução que o
renomeia, `ALTER TABLE … RENAME CONSTRAINT <existing> TO <declared>`, que não lê nenhuma linha. **O Goodb não compara as
condições: compare-as antes de executar.** Se não disserem o mesmo, adicione o check com a outra instrução.
Essa instrução não é dada para um `check(…)` de `rules`, nem para um check de um membro que também lê outra coluna: renomeie
esses à mão, ou mantenha o nome deles com `name:`.

Para renomeá-los com uma migration, pergunte primeiro pelo nome antigo, já que um banco criado pelas migrations nunca o teve:

```goml
postgres::sql {
  DO $$ BEGIN
    IF EXISTS (
      SELECT FROM pg_constraint
      WHERE conrelid = 'app.orders'::regclass AND conname = 'orders_status_check'
    ) THEN
      ALTER TABLE app.orders RENAME CONSTRAINT orders_status_check TO orders_status_oneof;
    END IF;

    IF EXISTS (
      SELECT FROM pg_constraint
      WHERE conrelid = 'app.invoices'::regclass AND conname = 'invoices_status_check'
    ) THEN
      ALTER TABLE app.invoices RENAME CONSTRAINT invoices_status_check TO invoices_status_oneof;
    END IF;
  END $$;
}
```

O SQLite não renomeia constraint, e o `ORM645` não dá essa instrução ali: grave a tabela de novo com o nome declarado, como
a mensagem diz.

### Defaults que a tabela precisa ter

Um `insert` que omite um membro com `@default`, ou uma coleção em uma coluna, deixa a coluna para o `DEFAULT` da tabela. Uma
tabela que o Goodb criou tem cada um. Uma que você assumiu pode não ter nenhum, ou ter outro, e então a linha recebe o que a
tabela diz: uma coluna opcional fica vazia, e uma obrigatória falha.

`baseline`, `apply` e `status` informam cada coluna dessas (`ORM645`), com a instrução que a corrige. Ela não muda nenhuma linha:

```sql
ALTER TABLE "app"."notes" ALTER COLUMN "kind" SET DEFAULT 'plain';
```

- O SQLite não muda um default no lugar, então a mensagem traz os passos para gravar a tabela de novo.
- Defaults são comparados pelo valor que dão, e não pelo texto: `CURRENT_TIMESTAMP` é `now()` no PostgreSQL, e
  `ARRAY[]::text[]` é a lista vazia. O Goodb não chama nenhuma função sua para comparar; o que ele não conseguiu comparar é um
  aviso.
- No SQLite, `CURRENT_TIMESTAMP` é outro default que `now()`: ele grava a hora sem a fração.
- Nada se pede de um membro cujo valor o próprio Goodb grava: `@default(session.x)`, `@concurrency` e a ordem de uma `List`. Nem
  de uma chave do SQLite que é o número da linha. Para uma entidade `external`, `ORM436` recusa um default ausente, e outro
  `DEFAULT` (ou uma coluna identity ou gerada) é um aviso em `status`, `apply` e `baseline`, sem tornar `status` `Diverged`.

### Um índice único sem constraint

Muitos bancos mantêm colunas únicas por um índice que não pertence a nenhuma constraint:

```sql
CREATE TABLE app.records (id text PRIMARY KEY, a text NOT NULL, b text NOT NULL, c text NOT NULL);
CREATE UNIQUE INDEX ux_records_dedup ON app.records (a, b, c);
```

<!-- example:goql
module app
-->
```goql
@table("records")
entity Record {
  id: String @primary
  a: String
  b: String
  c: String

  rules {
    unique(a, b, c, name: "ux_records_dedup")
  }
}
```

Um `unique` do schema é uma constraint, então o `ORM645` diz que ela falta no PostgreSQL e dá a instrução que transforma o
índice na constraint. Nada é construído de novo, e depois dela o `status --strict` fica em ordem:

```sql
ALTER TABLE "app"."records" ADD CONSTRAINT "ux_records_dedup" UNIQUE USING INDEX "ux_records_dedup";
```

A constraint fica com o nome que o schema diz. Se o índice tem outro, o PostgreSQL o renomeia, e a mensagem diz isso.

O índice precisa ser o que a constraint criaria: válido, sobre as mesmas colunas na mesma ordem, um `btree` com a ordem, a
collation e as classes de operador padrão, sem condição, expressão ou `INCLUDE`, sem `NULLS NOT DISTINCT`, e que não seja de uma
tabela particionada nem parte de um. Para qualquer outro, a instrução adiciona a constraint com um índice próprio.
Onde outra coisa tem o nome da constraint, a mensagem diz o que é e por que não serve. Renomeie-a ou remova-a
antes: até lá a instrução falha, com `42P07` quando é um índice.

Um `unique` com `where:` ou `distinct_nulls: false` também é um índice para o Goodb, e é comparado como tal (`ORM574`). O SQLite
aceita um índice único como a constraint, e não diz nada.

Um banco que uma versão anterior do Goodb migrou tem um histórico de outro formato (`ORM246`): descarte essa tabela, escreva a
primeira migration e registre-a com `baseline`.

## O que ainda não é possível

- **Nenhum schema gerado a partir de um banco.** Os arquivos `.goql` são escritos à mão.
- **Nenhuma conversão de valores** que outra ferramenta armazenou no SQLite em outro formato, descrita abaixo.

### Formatos do SQLite

O SQLite armazena o que um programa lhe dá, então cada programa tem o seu formato. O Goodb grava:

| Tipo | Armazenado como |
| --- | --- |
| `Decimal` | Texto, como `1.5` (uma coluna declarada numérica o converte, veja abaixo) |
| `Uuid` | Texto, em maiúsculas com hifens: `0F8FAD5B-D9CB-469F-A165-70867728950E` |
| `DateTime`, `LocalDateTime` | Texto, `yyyy-MM-dd HH:mm:ss.ffffff`, um `DateTime` em UTC |
| `Date` | Texto, `yyyy-MM-dd` |
| `Time` | Texto, `HH:mm:ss`, seguido de sete casas decimais quando há fração de segundo |

Um filtro compara o que está armazenado com o que o Goodb grava. Assim, um valor em outro formato pode **ser lido corretamente e ainda assim não ser
encontrado**:

| Armazenado por outra ferramenta | Lido | Encontrado por `==` |
| --- | --- | --- |
| `Uuid` em minúsculas, sem hifens ou como um BLOB de 16 bytes | Sim | Não |
| `DateTime` com um `T`, um offset ou sem decimais, ou como um número de dia juliano | Sim | Não |
| `LocalDateTime` com um `T` | Sim | Não |
| `Date` como um número de dia juliano | Sim | Não |
| `Time` como `13:45` ou `13:45:00.000000` | Sim | Não |
| `DateTime` como segundos desde 1970 | **Não** | Não |
| `Date` como `31/01/2024` ou `2024-01-31 00:00:00` | **Não** | Não |
| `Decimal` como número, em uma coluna declarada sem tipo | Sim | Não |

Uma referência compara do mesmo jeito, então uma linha que aponta para uma chave armazenada em outro formato é recusada pela chave estrangeira. Para usar
um banco desses, reescreva os valores uma vez nos formatos acima.

Uma coluna `Decimal` declarada `NUMERIC`, `REAL` ou `DECIMAL(…)` transforma o que o Goodb grava em um número de ponto flutuante, que mantém
cerca de 15 dígitos: `1234567890.1234567891` não volta como foi. Declare a coluna como `TEXT` para manter todos os dígitos.
