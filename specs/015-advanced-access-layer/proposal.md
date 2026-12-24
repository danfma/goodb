# Proposta — Goodb: Camada de Acesso Avançada (spec 015)

**Status**: proposta em evolução (sintaxe e escopo em revisão ativa com o mantenedor)
**Data**: 2026-08-09
**Origem**: extração de padrões de design de um documento de modelagem multi-tenant
JSONB-first, *re-elaborada* sobre um domínio próprio ("Estúdio" — plataforma de editoração)
para que a Goodb os expresse de forma idiomática e portável.

---

## 0. Contexto e objetivos

A Goodb hoje cobre: schema com herança flattened, constraints EdgeQL-style, CRUD com `with`/`returning`,
queries com shapes (to-one/to-many) e composição livre, SQL gerado **por build** por dialeto
(PostgreSQL referência, SQLite implementado).

Esta proposta formaliza **padrões de acesso** que a Goodb não expressa ainda, organizados em camadas
de dependência. Todas as decisões abaixo já incorporam as anotações do mantenedor (extensões por
provider, índices portáteis vs. de provider, sigilo de parâmetros com `@`, operadores legíveis,
`Json<Shape>` como cidadão central, tenant via trait).

### Princípios orientadores (desta proposta)

1. **Tipagem estática e segurança**: nada de campos dinâmicos sem *shape*. JSON é opaco **ou** tipado.
2. **Portabilidade por default, especialização explícita**: o que é universal fica na entidade;
   o que é de provider fica dentro de `provider { … }`, com diagnóstico claro nos demais dialetos.
3. **SQL build-time**: toda decisão de predicado, índice, coluna gerada e escopo é resolvida na
   geração; o runtime só binda parâmetros. Nenhuma compilação de query em runtime.
4. **Aditivo**: nenhum construct existente muda. Operadores nativos entram como identificadores
   nomeados (não símbolos ad hoc), declarados em `provider { … }`.

---

## 1. Domínio ilustrativo — "Estúdio"

Plataforma multi-tenant de editoração fictícia, para todos os exemplos. Exercita os padrões
extraídos sem reusar o domínio do documento de origem:

- `Editora` — tenant (organização dona do conteúdo).
- `Document` — conteúdo publicável (modelo documento JSONB-first).
- `Capitulo` — conteúdo relacional puro (FTS / trigram).
- `VetorSemantico` — embedding para busca semântica (HNSW cosine).
- `EventoLeitura` — analytics particionado por mês (retenção temporal).
- `Membro` / `Convite` — núcleo relacional multi-tenant.
- `ChaveApi` — autenticação global por hash (bypass do escopo de tenant).
- `Compartilhamento` — link público por token (token == id; leitura anônima global).

---

## 2. Decisões de design (resolvendo as 8 anotações)

Cada item abaixo registra a decisão, o porquê e (quando aplicável) as alternativas consideradas.

### 2.1 Extensões são declaradas **por provider** (anotação 1)

Extensões são artefatos de DB, não universais. `pgcrypto`/`vector`/`pg_trgm` são PostgreSQL;
`FTS5` é SQLite. Logo `require extension` vive **dentro** de `provider { … }`:

```goodbql
provider postgres {
  require extension "pgcrypto";    // gen_random_uuid()
  require extension "vector";      // halfvec(3072) + HNSW cosine
  require extension "pg_trgm";     // LIKE '%x%' via GIN
}

provider sqlite {
  require extension "FTS5";        // buscas textuais
}
```

O `SchemaSnapshot` carrega extensões por dialeto; o `SchemaDiffer` emite
`CREATE EXTENSION IF NOT EXISTS` apenas quando o target suporta.

### 2.2 Índices: portáteis (entidade) vs. de provider (anotação 2)

O `index gin on (body_trgm)` do rascunho quebra portabilidade — correto. Separa-se:

- **Índices portáteis** (nível entidade): simples, compostos, parciais sobre **colunas** — rendem
  em qualquer dialeto (B-tree é ubíquo). O método default é B-tree; não se declara método.
- **Índices de provider** (dentro de `provider postgres { … }`): método/opclass específicos
  (`gin`, `gin_trgm_ops`, `text_pattern_ops`, `halfvec_cosine_ops`). Escritos uma vez,
  explícitos; ausência nos demais dialetos é apenas "otimização não disponível", não erro.

```goodbql
entity Capitulo {
  id: Uuid { constraint primary; }
  body: String;

  // portátil — rende em qualquer dialeto
  index on (slug);
  index on (editora_id, published_at) as ix_doc_org_date;
  index on (status) where (status == "published");
  index on (lower(email));                       // expressão sobre coluna

  provider postgres {
    index gin on (body) using (gin_trgm_ops);    // LIKE '%x%' acelerado (PG-only)
    index gin on (fts);                          // tsvector (PG-only)
  }
  provider sqlite {
    // sem equivalente para trigram; FTS5 cobre busca via tabela virtual externa (futuro)
  }
}
```

O IR ganha `CreateIndexStatement` (com campo de método/opclass opcional) e o `SchemaSnapshot`
passa a incluir índices. A migração ganha `CreateIndex`/`DropIndex`.

### 2.3 Parâmetros prefixados com `@` (anotação 3)

Hoje `where w.name == name` é ambíguo (campo vs. parâmetro); o parser atual desambigua por escopo.
Para a linguagem crescer (mais tipos de expressão, literais no RHS, operadores), a ambiguidade
vira fonte de bugs. Propõe-se **prefixar parâmetros com `@`** em toda a DSL:

```goodbql
query recent_documents(@editora_id: String, @limit: Int, @offset: Int) {
  from Document d
  where d.editora_id == @editora_id
  order by d.published_at desc
  limit @limit offset @offset
  select d
}
```

**Custos/impacto** (esta é a única mudança *breaking* da proposta):
- Quebra a sintaxe de query/mutation existente — exige tooling de migração (renomeia `name` → `@name`
  em todas as assinaturas e referências de parâmetro).
- Como os parâmetros já geram métodos C# tipados, a superfície pública (API gerada) é **idêntica**;
  só a fonte `.goql` muda.
- Reserva a classe `@` (não pode ser usado para outra coisa).

**Alternativa considerada (e rejeitada por enquanto)**: manter como está e resolver por escopo.
Rejeitada porque o ganho de legibilidade ("sabe-se o que é entrada") e a eliminação da classe de
bugs de sombreamento campo/parâmetro superam o custo da migração pontual. **Decisão final fica
aberta** — é a única anotação que sugere breaking change e merece confirmação antes de avançar.

> **Conflito resolvido**: este prefixo proíbe a sintaxe `@contains` para operadores nativos (que o
> rascunho original usava). Por isso os operadores nativos viram **identificadores nomeados**
> (seção 2.4), o que aliás atende melhor à anotação 4.

### 2.4 Operadores legíveis e nomeados (anotação 4)

**Lógicos**: troca de símbolos por palavras-chave. Hoje só `&&` é suportado; `||`/`!` estão
deferidos. Em vez de adicionar `||`/`!` como símbolos, adotar `AND`/`OR`/`NOT` (mais legíveis,
alinhado ao SQL e ao EdgeQL):

```goodbql
where d.status == "published" AND (d.editora_id == @org OR @is_root)
where NOT (d.status == "archived")
```

**Comparação (`==`)**: **decisão aberta**. Os símbolos atuais são `== != < <= > >=` para comparação
e `=` para *assignment* em mutations. As alternativas são:

- **(A) Manter `==` para equals** (recomendado): distingue claramente comparação (`==`) de
  assignment (`=`), alinhado a C#/F#/Rust/EdgeDB. Adicionar `=` como alias para equals seria
  *ambíguo* com assignment já existente — exigiria reviver `:=` para assignment, quebra maior.
- **(B) Adotar `=` para equals e `:=` para assignment**: mais "SQL-like", mas quebra mutations
  existentes e a percepção de igualdade do C# user.

**Recomendação**: manter `==` (opção A). É a única que não quebra nada e mantém a distinção
comparação/atributo legível. `NOT/AND/OR` entram como adição pura.

**Operadores nativos** (escape para capacidades de provider): identificadores nomeados, *não*
símbolos. Declarados uma vez em `provider { … }` e referenciados por nome:

```goodbql
provider postgres {
  operator contains     "@>": (Json, Json) -> Bool;   // esquerda CONTÉM direita (jsonb @>)
  operator contained_in "<@": (Json, Json) -> Bool;   // esquerda está CONTIDA na direita (jsonb <@)
  operator cosine_dist "<=>": (Vector, Vector) -> Double;
  operator matches   "@@": (Tsvector, Tsquery) -> Bool;
}
```

> **Nota**: `jsonb` não tem operador de interseção `&&` (esse é de arrays nativos do PostgreSQL, e
> `&&` já é o AND lógico legado da DSL). "Alguma tag em comum" não entra nesta fase; "tem esta tag"
> usa `contains` — o PostgreSQL aceita `'["a","b"]'::jsonb @> '"a"'::jsonb`.

Uso:
```goodbql
where d.data.tags contains @tag
order by (v.embedding cosine_dist @qvec) asc
where c.fts matches @query
```

Isso mantém **identificadores = declarativos** (regra de ouro) e é legível sem decorar símbolos.
Ausência de um operador num dialeto vira diagnóstico localizado (não fallback silencioso).

### 2.5 `Json<Shape>` — JSON tipado (anotação 5) — **a peça central**

O foco da Goodb é *expressivo, rápido, sem campos dinâmicos sem tipo*. Então JSON não pode ser só
opaco. Propõem-se **três níveis** de JSON, todos com a mesma coluna física (`jsonb`/`TEXT`):

```goodbql
shape DocumentData {
  editora_id: String;           // snake no doc
  status:      String;
  title:       String;          // chave canônica
  tags:        String[];        // array
  meta:        Json;            // sub-objeto opaco (unknown dentro)
  // coalesce com chave legada: o shape declara os aliases de leitura
  price?:      Decimal as legacy("Price");
}

entity Document {
  id: Uuid { constraint primary; }
  data: Json<DocumentData>;     // TIPADO — navegação validada em build
  ...
}
```

**Três níveis:**
- `Json` — opaco (existe hoje). Round-trip sem inspeção.
- `Json<Shape>` — tipado. Navegação `d.data.title` é validada contra o shape em build-time;
  erros de chave/tipo viram diagnóstico (ORM0xx), não runtime.
- `Json<Shape> validated` — tipado + constraint de shape em runtime (valida que o doc casa o shape).
  Para fronteiras não-confiáveis. Opcional, pois tem custo.

**Navegação direta é o default** (anotação 7): `d.data.title`, `d.data.tags`, `d.data.meta` —
exatamente como navegação de ref, mas sobre o JSON. O gerador emite `(data ->> 'title')` (PG) ou
`json_extract(data, '$.title')` (SQLite). Sem aprendizado de sintaxe nova.

**Colunas geradas reusam o shape** (conecta com 2.6): quando você promove uma chave do shape a
coluna física indexável, a expressão é gerada a partir do *caminho tipado* — não string mágica:

```goodbql
entity Document {
  id: Uuid { constraint primary; }
  data: Json<DocumentData>;
  // promoted: reusa a navegação do shape; o gerador sabe o tipo e o path
  generated column status      from data.status;
  generated column published_sort from parse_iso(data.published_at);
  generated column price       from to_numeric(data.price);
}
```

Sem `Json<Shape>`, colunas geradas sobre JSON seriam strings cruas (`data ->> 'status'`) —
exatamente o que a Goodb quer evitar. O shape é o que torna a promoção *tipada e segura*.

### 2.6 Colunas geradas (promoção de JSON para coluna física)

Nasce da combinação de `Json<Shape>` (2.5) + helpers de provider (2.7). Sintaxe:

```goodbql
entity Document {
  id: Uuid { constraint primary; }
  data: Json<DocumentData>;

  // promoção tipada — reusa a navegação do shape
  generated column status        from data.status;
  generated column title_canonical from coalesce(data.title, data.legacy_title);
  generated column published_sort from parse_iso(data.published_at) stored;
  generated column price         from to_numeric(data.price) stored;
}
```

**Regras** (preservadas do padrão original):
- Coluna gerada avalia em *todas* as linhas → helpers de cast precisam ser **null-safe**
  (`to_numeric("TBD")` devolve NULL, não estoura).
- Coluna gerada **não** pode ser chave de partição (part-key é coluna real, escrita explicitamente).
- `STORED` é o default; o gerador emite `GENERATED ALWAYS AS (expr) STORED`.

**Sem `Json<Shape>`**: a expressão teria que ser literal SQL cru dentro de `provider { … }`
(pois o parser não saberia validar `data ->> 'status'`). Com shape, é tipada e portável.

### 2.7 Helpers e tipos de provider (suporte a 2.5/2.6)

Funções `IMMUTABLE` null-safe (necessárias para colunas geradas) e tipos especializados são
declarados por dialeto:

```goodbql
provider postgres {
  func parse_iso(s: String) -> DateTime;      // IMMUTABLE null-safe
  func to_numeric(s: String) -> Decimal;      // IMMUTABLE null-safe
  func to_tsvector(s: String) -> Tsvector;
  func rank(t: Tsvector, q: Tsquery) -> Double;
  type Tsvector;                              // nativo do PG
  type Tsquery;
  type Vector(n: Int);                        // halfvec(n)
}
provider sqlite {
  // parse_iso/to_numeric viram expressões equivalentes em SQLite
  func parse_iso(s: String) -> DateTime;
}
```

Sem o helper declarado para o dialeto-alvo, a coluna gerada/operador vira diagnóstico
("`parse_iso` indisponível em sqlite").

> **Imutabilidade (PostgreSQL)**: coluna gerada só aceita expressões `IMMUTABLE`. O cast direto
> `text → timestamptz` **não** é imutável (depende do `TimeZone` da sessão), e `to_numeric` precisa
> ser null-safe. Logo `parse_iso`/`to_numeric` não podem ser mapeados para casts nativos: o provider
> os implementa como funções-wrapper `IMMUTABLE` criadas pela migração (fuso fixo em UTC, `NULL`
> em entrada inválida). A criação desses wrappers é parte do `require`/setup do provider.

### 2.8 Sem `container(data)` (anotação 6)

Rejeitado. O "modelo documento" emerge naturalmente de `Json<Shape>` + colunas geradas + índices
sobre as colunas promovidas. Não há trait mágico que muda a semântica de leitura — a leitura é
sempre `SELECT … FROM`, e a projeção usa o shape para desserializar o `data` no tipo canônico
do domínio. Mantém a linguagem **honestamente tipada** (anotação 5).

### 2.9 Traits — composição "Lego" com comportamento herdável (anotação 8)

> **Decidido em 2026-11-04**: `trait` é um construct próprio (não estende `abstract entity`),
> o comportamento é herdado **implicitamente** como *default virtual* (à la *default interface
> method* do C#) e só muda com `override` explícito. Blocos reutilizáveis (`expression`/`assignment`)
> vivem em `extension for`, com sintaxe inspirada em Rust.

#### Por que `trait` e não `abstract entity`

`abstract entity` (spec 012) evoca herança de tabelas, como nos ORMs ("é-um", hierarquia, às vezes
duas tabelas). `trait` é **composição**: peças combináveis, sem relação "é-um", **sempre achatadas**
na tabela da entidade. `abstract entity` segue existindo, inalterado, para reuso de estrutura +
constraints; **não** ganha comportamento.

#### Anatomia

Um trait carrega **membros** (viram colunas, como na 012) e **comportamentos nomeados**. O nome
é o que torna cada comportamento sobrescrevível e diagnosticável.

```goodbql
trait TenantOwned {
  editora_id: String;
  scope tenant on (editora_id);          // predicado automático em from/update/delete
  stamp editora_id when absent;          // carimbo não-sobrescrevente no insert
}

trait Audited {
  created_at: DateTime { annotation audit created; }
  updated_at: DateTime { annotation audit updated; }
}

trait SoftDelete {
  deleted_at: DateTime?;
  filter alive where self.is_alive();                 // filtro global automático
  delete becomes update self.mark_deleted();          // delete vira UPDATE
}
```

| Comportamento | Cardinalidade por entidade | Composição entre traits |
|---|---|---|
| `scope <nome> on (…)` | 1 | conflito se 2 traits declaram (ver abaixo) |
| `stamp <membro> …` | 1 por membro | conflito se 2 traits carimbam o mesmo membro |
| `filter <nome> where …` | N | **cumulativo** (`AND` entre todos) |
| `delete becomes …` | 1 | conflito se 2 traits declaram |

#### `extension for` — blocos reutilizáveis (estilo Rust)

Fragmentos reutilizáveis ficam em `extension for <Trait|Entity> { … }`, análogo a um `impl` do Rust.
`self` é explícito, o que elimina a ambiguidade campo/nome (todo membro é `self.x`; identificador
solto é parâmetro do fragmento).

```goodbql
extension for SoftDelete {
  expression is_alive(self) -> Bool {
    self.deleted_at is null
  }

  assignment mark_deleted(self) {
    self.deleted_at = now();
  }
}

extension for Document {                              // também vale para entidade concreta
  expression published_since(self, since: DateTime) -> Bool {
    self.status == "published" AND self.published_sort >= since
  }
}
```

- **`expression`**: puro, retorna valor, **inlinado no SQL em build**. Corpo é uma única
  expressão (cauda, como Rust). Sem efeitos colaterais, sem acesso a runtime.
- **`assignment`**: conjunto de atribuições a membros de `self`, usável em `update …` /
  `delete becomes update …`. Não retorna valor. (Não usei `mutation` para não colidir com a
  unidade de topo `mutation nome(…) { … }`, que gera um método C#.)
- **Uso em queries**: `where d.is_alive()`, `where d.published_since(@since)` — o mesmo fragmento
  que alimenta o `filter` do trait pode ser chamado explicitamente.
- **Tipagem**: `self` é o trait/entidade do `for`; o corpo é validado contra os membros dele **na
  declaração** (não só no uso). Retorno anotado (`-> Bool`) é recomendado; inferido é aceito.
- **Sem equivalente C#**: fragmentos existem só em build-time (Princípios III/V — nada de
  compilação de query em runtime). O trait vira `interface` C# apenas com os membros.

#### Herança virtual e `override`

Quem `extending` um trait recebe **todos** os comportamentos como default. Mudar exige `override`
explícito, nomeando o alvo:

```goodbql
entity Document extending TenantOwned, Audited, SoftDelete {
  // herda: scope tenant, stamp editora_id, filter alive, delete becomes mark_deleted
}

entity Rascunho extending TenantOwned, SoftDelete {
  // troca só o filtro "alive": rascunhos continuam visíveis mesmo na lixeira
  override filter alive where self.deleted_at is null OR self.status == "draft";

  // opt-out explícito do tenant (ex.: tabela de referência global)
  override scope tenant none;
}

extension for Rascunho {
  override expression is_alive(self) -> Bool {   // sobrescrever o fragmento também vale
    self.deleted_at is null OR self.status == "draft"
  }
}
```

- `override` sem alvo herdado ⇒ erro (evita typo silencioso). Herdar sem `override` ⇒ ok.
- Despacho é **estático, resolvido por entidade em build** (*monomorfização*): se `Rascunho`
  sobrescreve `is_alive`, o `filter alive` herdado passa a usá-lo. Sem despacho em runtime.
- `unscoped` (modificador de entidade da versão anterior) vira açúcar para **não** estender
  trait de escopo; `override scope tenant none` cobre o caso de estender e desligar.

#### Conflitos (regra do "diamante", como no C#)

Dois traits declarando o mesmo comportamento singular (`scope`, `delete becomes`, `stamp` do mesmo
membro) é **erro de compilação** (ORM0xx) até a entidade desambiguar com `override`:

```goodbql
trait Archivable { archived_at: DateTime?; delete becomes update self.mark_archived(); }

entity X extending SoftDelete, Archivable { }
//     ^ ORM0xx: `delete becomes` declarado por SoftDelete e Archivable — use `override`.

entity Y extending SoftDelete, Archivable {
  override delete becomes update self.mark_deleted();
}
```

`filter` não conflita (acumula com `AND`); para trocar um filtro de um trait, `override filter <nome>`.

#### Onde o comportamento se aplica (contrato a validar na spec)

| Operação | `scope` | `filter` | `stamp` | `delete becomes` |
|---|---|---|---|---|
| `from` / `select` | ✔ | ✔ | — | — |
| `update` | ✔ | ✔ | — | — |
| `delete` | ✔ | ✔ | — | reescreve para `update` |
| `insert` | valida/estampa | — | ✔ | — |
| junção, `into`, shape aninhado (to-one/to-many), backlink, CTE `with` | **✔ (obrigatório)** | **✔ (obrigatório)** | — | — |

A última linha é o **alto risco**: se o predicado não for propagado às junções e à agregação JSON
da 009, uma linha de outro tenant (ou apagada) vaza por navegação aninhada. Precisa de teste de
conformidade dedicado por dialeto.

#### Estados do escopo (preservados)

Três estados materializados num `ITenantScope` (nova abstração em `Abstractions`): `Root`
(vê tudo), `ForTenant(id)`, `None` (binda sentinela que casa 0 linhas — nunca matcha org real).
O predicado é injetado na geração (build-time); apenas o valor de `$tenant` é bound em runtime.

#### Tooling: nada implícito sem ser visível

Como a herança é implícita, o **efeito** tem que ser inspecionável (Princípio IV):

- `goodb schema explain Document` lista cada comportamento efetivo, sua origem
  (`herdado de SoftDelete` / `override em Document`) e o SQL expandido.
- Hover no editor mostra o predicado injetado; o snapshot de SQL dourado já cobre o resultado.
- Comportamentos **não** geram DDL (só os membros viram colunas), então não entram no diff de
  migração além das colunas.

#### Alternativas consideradas

- **Só interfaces + redefinição obrigatória em cada entidade**: explícito, mas esquecer uma linha
  em uma entidade nova vaza tenant sem erro. Rejeitado como default de segurança; o `override`
  explícito dá o mesmo ganho de legibilidade com default seguro.
- **Macros**: adiadas. Exigem higiene e diagnóstico no ponto de expansão. `expression`/`assignment`
  já são o subconjunto tipado e puro; foram desenhados para poder crescer até macros (úteis para
  *query builders*) sem quebrar sintaxe.
- **Diretiva de módulo** (`tenant …` no módulo): não compõe, não é sobrescrevível por entidade.

---

## 3. Síntese da sintaxe proposta (resumo executivo)

| Construct | Sintaxe | Portável? |
|---|---|---|
| Parâmetro | `@name: Type` | — |
| Operadores lógicos | `AND OR NOT` | sim |
| Comparação | `== != < <= > >=` | sim |
| Operador nativo | `x contains @y` (declarado em `provider`) | por dialeto |
| Índice simples/composto/parcial/expressão | `index on (cols) [where (…) [as name]` | sim |
| Índice de provider | `provider postgres { index gin on (col) … }` | explícito |
| Coluna gerada | `generated column x from data.path [stored]` | sim (com shape) |
| JSON opaco | `Json` | sim |
| JSON tipado | `Json<Shape>` + `shape X { … }` | sim |
| Funções/types de provider | `provider postgres { func …; type …; }` | por dialeto |
| Extensões | `provider postgres { require extension "…"; }` | por dialeto |
| Trait | `trait X { membros + comportamentos nomeados }` + `extending X` (herda como default virtual) | sim |
| Override | `override filter alive where …` / `override scope tenant none` | sim |
| Extension | `extension for X { expression f(self) -> T { … }  assignment g(self) { … } }` | sim (build-time) |
| Tenant | `trait TenantOwned { scope tenant on (col); stamp col when absent; }` | sim |
| Auditoria | `annotation audit created/updated` | sim |
| Soft delete | `trait SoftDelete { filter alive where self.is_alive(); delete becomes update self.mark_deleted(); }` | sim |
| Paginação offset | `limit @l offset @o` | sim |
| Paginação keyset | `keyset on (cols) cursor @c` | sim |
| Agregados | `count() / sum() / avg() / min() / max()` + `group by` | sim |
| Upsert | `unless conflict on (cols) [else update … | do nothing]` | sim (PG, SQLite ≥3.35) |
| Vetor | `Vector(n)` + `cosine_dist` + `index hnsw` (provider) | PG |
| FTS | `Tsvector` gerada + `matches` (provider) | PG (FTS5 no SQLite, futuro) |
| Localizado | `Localized<en, pt, es>` | sim |
| Particionamento | `partition by range (col)` + `partition …` | PG |
| Polimorfismo | `discriminator (col)` em `abstract entity` | sim |

---

## 4. Camadas de dependência e fases sugeridas

| Fase | Itens | Racional |
|---|---|---|
| **F1 — Fundação** | 2.3 (`@` params), 2.4 (`AND/OR/NOT`), 2.7 (provider funcs/types), 2.1 (extensões) | Desbloqueia todas as demais. Único breaking: `@` (confirmar antes). |
| **F2 — Desempenho** | 2.2 (índices), paginação (offset + keyset), agregados | Maior lacuna funcional; índice sozinho já justifica. |
| **F3 — Documento** | 2.5 (`Json<Shape>`), 2.6 (colunas geradas), 2.8 (sem container) | Tese central; depende de F1. |
| **F4 — Tenant + auditoria** | 2.9 (traits: tenant/audit/soft-delete) | Seguro-por-default. |
| **F5 — Escrita avançada** | upsert, soft delete (via trait) | Padrões operacionais universais. |
| **F6 — Especializados** | vetor, FTS, localizado, partição, polimorfismo | Sob demanda; cada um independente. |

---

## 5. Exemplos completos no domínio Estúdio

### 5.1 Schema com traits, JSON tipado, índices, colunas geradas

```goodbql
module estudio;

// === Shapes JSON (contratos do documento) ===

shape DocumentData {
  editora_id:    String;
  status:        String;                       // "draft" | "published" | "archived"
  title:         String;
  legacy_title:  String?;                      // compat durante migração
  slug:          String;
  tags:          String[];
  published_at:  String?;                      // ISO-8601 como string no JSON
  price?:        Decimal as legacy("Price");   // alias legado
  meta:          Json;                         // sub-bag opaca
}

// === Traits (membros + comportamentos nomeados, herdados como default virtual) ===

trait TenantOwned {
  editora_id: String;
  scope tenant on (editora_id);                // predicado automático
  stamp editora_id when absent;                // não-sobrescrevente
}

trait Audited {
  created_at: DateTime { annotation audit created; }
  updated_at: DateTime { annotation audit updated; }
}

trait SoftDelete {
  deleted_at: DateTime?;
  filter alive where self.is_alive();          // filtro global automático
  delete becomes update self.mark_deleted();   // delete vira UPDATE
}

extension for SoftDelete {
  expression is_alive(self) -> Bool {
    self.deleted_at is null
  }

  assignment mark_deleted(self) {
    self.deleted_at = now();
  }
}

// === Entidades ===

entity Editora {
  id: Uuid { constraint primary; }
  name: String;
  slug: String { constraint unique; }
}

entity Document extending TenantOwned, Audited, SoftDelete {
  id: Uuid { constraint primary; }
  data: Json<DocumentData>;                    // documento verbatim + tipado

  // colunas geradas reusam o shape (navegação tipada → expressão SQL)
  generated column status        from data.status;
  generated column slug          from data.slug;
  generated column title_canonical from coalesce(data.title, data.legacy_title);
  generated column published_sort from parse_iso(data.published_at) stored;
  generated column price         from to_numeric(data.price) stored;

  constraint unique on (editora_id, slug);     // alvo do `unless conflict` em ensure_slug

  // índices portáteis (B-tree, qualquer dialeto)
  index on (editora_id, published_sort) as ix_doc_org_date;
  index on (status) where (status == "published");

  provider postgres {
    index gin on (title_canonical) using (gin_trgm_ops);   // substring LIKE '%x%'
  }
}

entity Capitulo {
  id: Uuid { constraint primary; }
  document: Document;                          // ref
  body: String;
  slug: String;

  index on (slug);
  index on (document);

  provider postgres {
    require extension "pg_trgm";
    type Tsvector;
    type Tsquery;
    generated column fts from to_tsvector(body) stored;
    index gin on (fts);
    index gin on (body) using (gin_trgm_ops);
  }
}

entity VetorSemantico {
  id: Uuid { constraint primary; }
  document: Document;
  embedding: Vector(1536);                     // PG-only (halfvec)

  provider postgres {
    require extension "vector";
    index hnsw on (embedding) using (halfvec_cosine_ops);
  }
}

entity EventoLeitura extending TenantOwned partition by range (occurred_at) {
  id: Long;
  occurred_at: DateTime;                       // part-key — DEVE estar na PK e em todo unique
  batch_id: Uuid;
  tipo: String;                                // discriminator
  payload: Json;
  constraint primary on (occurred_at, id);
  constraint unique on (occurred_at, batch_id); // PG exige a part-key em constraints unique
}

partition EventoLeitura "2026_08" from ("2026-08-01") to ("2026-09-01");
partition EventoLeitura default;

entity Compartilhamento unscoped {             // leitura pública global por token == id
  id: Uuid { constraint primary; }
  document: Document;
  expires_at: DateTime?;
}

entity ChaveApi {
  id: Uuid { constraint primary; }
  key_hash: String;                            // lookup de auth é global (bypass do escopo)
  status: String;
  index on (key_hash) where (status == "active");
}

// === Provider-level declarations ===

provider postgres {
  require extension "pgcrypto";
  require extension "vector";
  require extension "pg_trgm";

  operator contains     "@>": (Json, Json) -> Bool;
  operator contained_in "<@": (Json, Json) -> Bool;
  operator cosine_dist "<=>": (Vector, Vector) -> Double;
  operator matches   "@@": (Tsvector, Tsquery) -> Bool;

  func parse_iso(s: String) -> DateTime;
  func to_numeric(s: String) -> Decimal;
  func to_tsvector(s: String) -> Tsvector;
  func rank(t: Tsvector, q: Tsquery) -> Double;
  func lower(s: String) -> String;

  type Tsvector;
  type Tsquery;
  type Vector(n: Int);
}

provider sqlite {
  require extension "FTS5";
  func parse_iso(s: String) -> DateTime;
  func to_numeric(s: String) -> Decimal;
  // cosine_dist, contains, matches: indisponíveis → diagnóstico se referenciados
}
```

### 5.2 Queries — paginação, agregados, JSON tipado, busca

```goodbql
// offset/limit + total (admin com count)
query recent_documents(@editora_id: String, @limit: Int, @offset: Int) {
  from Document d
  where d.editora_id == @editora_id AND NOT (d.status == "archived")
  order by d.published_sort desc
  limit @limit offset @offset
  select d
}

// keyset (cursor opaco, estável) — para listagens grandes
query feed(@editora_id: String, @after: Cursor?, @limit: Int) {
  from Document d
  where d.editora_id == @editora_id
  order by d.published_sort desc, d.id desc
  keyset on (published_sort, id) cursor @after
  limit @limit
  select d
}

// agregados + group by
query document_counts(@editora_id: String) {
  from Document d
  where d.editora_id == @editora_id
  group by d.status
  select { status = d.status, total = count() }
}

// JSON tipado — navegação direta (default), validada em build
query docs_by_tag(@editora_id: String, @tag: String) {
  from Document d
  where d.editora_id == @editora_id AND d.data.tags contains @tag
  order by d.published_sort desc
  select d
}

// projeção com navegação no shape (gera record estático)
query document_titles(@editora_id: String, @lang: Language) {
  from Document d
  where d.editora_id == @editora_id
  select {
    id = d.id,
    title = d.data.title,
    status = d.data.status
  }
}

// busca textual (PG: tsvector; SQLite: FTS5 via provider)
query search_capitulos(@q: String) {
  from Capitulo c
  where c.fts matches @q
  order by rank(c.fts, @q) desc
  select c
}

// busca semântica (PG-only: HNSW cosine)
query semantic_search(@qvec: Vector(1536), @limit: Int) {
  from VetorSemantico v
  order by (v.embedding cosine_dist @qvec) asc
  limit @limit
  select v
}
```

### 5.3 Mutations — upsert, soft delete via trait, with-flow

```goodbql
// upsert idempotente
// (a construção `Shape { … }` e a atribuição por caminho `d.data.title = …` são sintaxe
//  nova proposta — ver ponto em aberto 6 na seção 7)
mutation ensure_slug(@slug: String, @titulo: String) {
  insert Document d {
    d.id = gen_uuid(),
    d.data = DocumentData { slug = @slug, title = @titulo, status = "draft", tags = [], meta = {} }
  }
  unless conflict on (editora_id, slug)      // casa com `constraint unique on (editora_id, slug)`
  else update d set { d.data.title = @titulo }
  returning d
}

// append-only dedup (mesma tx). editora_id vem do trait TenantOwned (`stamp`), não é passado aqui.
mutation record_batch(@batch_id: Uuid, @evt: Json) {
  insert EventoLeitura e {
    e.occurred_at = now(),
    e.batch_id = @batch_id,
    e.payload = @evt
  }
  unless conflict on (occurred_at, batch_id) do nothing
}

// soft delete via trait (delete vira UPDATE deleted_at = now())
mutation archive_document(@id: Uuid) {
  delete Document d where d.id == @id
}

// with-flow: cria pai, reusa id no filho
mutation create_doc_with_capitulo(
  @did: Uuid, @slug: String, @titulo: String,
  @cid: Uuid, @body: String) {
  with d = (insert Document x {
    x.id = @did,
    x.data = DocumentData { slug = @slug, title = @titulo, status = "draft", tags = [], meta = {} }
  })
  insert Capitulo c {
    c.id = @cid,
    c.document = d,                // FK flui do binding
    c.body = @body,
    c.slug = @slug
  }
  returning c.id
}
```

---

## 6. Alinhamento à constituição (v2.1.0)

| Princípio | Status | Nota |
|---|---|---|
| **I. DX** | PASS | Operadores legíveis (`AND/OR/NOT`, `contains`), `@params` desambígua, `Json<Shape>` dá autocomplete e diagnósticos. |
| **II. Estabilidade** | CONDICIONAL | Tudo é aditivo **exceto** `@params` (2.3) — único breaking, precisa de decisão e tooling de migração. |
| **III. Statically-known** | PASS | `Cursor`, agregados, `Json<Shape>`, `Localized`, shapes — todos geram records estáticos. Tenant é metadata de schema (trait), não load-state. |
| **IV. Tooling** | PASS | Cada construct tem que virar: gramática tree-sitter (já existe), diagnóstico localizado (ORM0xx), snapshot de SQL dourado, testes de conformidade por dialeto. |
| **V. Performance** | PASS | Predicado de tenant, índices, colunas geradas, upsert — resolvidos na geração; runtime só binda parâmetros. |
| **VI. Quality** | PASS | Cada item: failing test → implementação → conformidade por dialeto + snapshot de SQL. |

---

## 7. Pontos em aberto (precisam decisão do mantenedor)

### Decisões de 2026-12-24

- **F0 criada, antes da F1**: árvore de expressões, `@params` e `limit/offset` viram a spec
  `016-predicate-expressions`. Onde esta proposta divergir da 016, vale a 016.
- **Operadores lógicos**: ficam `&&`, `||` e `!`, pela proximidade com o C#. Isso substitui o
  `AND/OR/NOT` da seção 2.4 e dos exemplos; a 003 já havia removido `and`/`or`.
- **`@params`**: aprovado, entra na F0.
- **`optional` dentro de `||` ou `!`**: erro de build; pode ser afrouxado depois.
- **Representação C# do JSON tipado**: deve ser opção do usuário na declaração. Sintaxe a definir.
- **Builders**: importantes para queries dinâmicas. Devem fazer parte da linguagem, ser seguros por
  default e abrir espaço para customização só de forma explícita. Sintaxe a definir.
- **Macros**: adiadas; se vierem, a direção é algo próximo de definições genéricas.

### Pontos

1. **Decidido (2026-12-24), entra na F0.** **`@params` (2.3)** — confirma o breaking change com tooling de migração, ou mantém resolução
   por escopo? **Único item breaking da proposta.**
2. **Decidido: mantém `==`, como na 003.** **`==` vs `=` para equals (2.4)** — recomendado manter `==` (comparação) e `=` (assignment).
   Confirmar?
3. **`Json<Shape> validated` (2.5)** — vale o custo de validação em runtime para fronteiras
   não-confiáveis, ou só `Json<Shape>` (tipagem build-time) já basta?
4. ~~**Traits (2.9)**~~ — **decidido (2026-11-04)**: construct `trait` próprio, comportamento herdado
   como default virtual, `override` explícito, fragmentos em `extension for`.
5. **Particionamento e polimorfismo (F6)** — confirma prioridade dentro de F6, ou adia para depois
   de F1–F5?
6. **Construção e atualização de `Json<Shape>` (2.5)** — mutations precisam criar (`DocumentData { … }`)
   e alterar por caminho (`d.data.title = …`, lowering para `jsonb_set`/`json_set`). Sintaxe e
   semântica (merge vs. replace, arrays) ainda não definidas.
7. **Keyword do fragmento de atribuição (2.9)** — `assignment` é provisório (`mutation` colide com a
   unidade de topo; alternativas: `setter`, `patch`, `change`).
8. **Visibilidade de `extension for` entre módulos (2.9)** — fragmentos são visíveis só no módulo do
   trait/entidade, ou exportáveis? Impacta reuso de `SoftDelete`/`TenantOwned` como biblioteca.
9. **Propagação de `scope`/`filter` a junções, shapes aninhados, backlinks e CTEs (2.9)** — o contrato
   está na tabela "Onde o comportamento se aplica"; confirmar que é sempre obrigatório (sem bypass
   por query) e se `ITenantScope.Root` ignora também `filter` ou só `scope`.

---

## 8. Próximos passos

1. **Decidir os pontos em aberto** (seção 7) — idealmente em uma passada.
2. **Formalizar como spec SpecKit**: rodar `/speckit-specify` para **F1 + F2** (maior ganho,
   menor risco) — depois expandir para F3–F6.
3. **Prototipar o menor-ganho-risco**: `limit/offset` (o IR já existe, só falta a gramática
   ligar) e `AND/OR/NOT` (o `check` já faz o lowering `||`→OR).
