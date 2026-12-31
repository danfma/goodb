---
editLink: false
search: false
---

<script setup>
import { onMounted } from 'vue';
import { redirectFromHash } from '../../.vitepress/redirect.mjs';

const anchors = {
  "a-default-that-a-function-gives": "schema-basics#um-default-dado-por-uma-função",
  "a-key-names-every-column-it-has": "references-and-collections#uma-chave-nomeia-todas-as-colunas-que-tem",
  "a-schema-that-runs-on-postgresql-alone": "../../guides/custom-types-and-database-features",
  "the-databases-of-a-project": "../../guides/custom-types-and-database-features",
  "a-uuid-of-version-7": "schema-basics#um-uuid-de-versão-7",
  "annotations": "../../guides/types-and-constraints",
  "assigned-values": "../../guides/types-and-constraints",
  "bag": "references-and-collections#bag",
  "bytes": "../../guides/types-and-constraints",
  "check-constraints": "../../guides/types-and-constraints",
  "checks-written-in-sql": "../../guides/types-and-constraints",
  "collections": "references-and-collections#coleções",
  "collections-of-values": "references-and-collections#coleções-de-valores",
  "collections-with-a-table-of-their-own": "references-and-collections#coleções-com-tabela-própria",
  "column-order": "../../guides/custom-types-and-database-features",
  "column-types": "../../guides/custom-types-and-database-features",
  "column-types-of-a-function": "../../guides/custom-types-and-database-features",
  "comments": "schema-basics#comentários",
  "constraint-names": "../../guides/types-and-constraints",
  "creating-the-function": "../../guides/custom-types-and-database-features",
  "current-sample": "schema-basics#exemplo-atual",
  "database-names": "../../guides/custom-types-and-database-features",
  "databases-created-by-earlier-versions": "../../guides/custom-types-and-database-features",
  "databases-created-by-earlier-versions-and-changing-delete-rules": "references-and-collections#bancos-criados-por-versões-anteriores-e-mudança-de-regras-de-exclusão",
  "datetime": "../../guides/types-and-constraints",
  "decimal": "../../guides/types-and-constraints",
  "entity": "schema-basics#entidade",
  "extensions-of-postgresql": "../../guides/custom-types-and-database-features",
  "external-entities": "../../guides/custom-types-and-database-features",
  "foreign-keys": "references-and-collections#chaves-estrangeiras",
  "from-the-earlier-syntax": "../../guides/types-and-constraints",
  "functions-of-the-database": "../../guides/custom-types-and-database-features",
  "indexes": "../../guides/types-and-constraints",
  "json": "../../guides/types-and-constraints",
  "keys-of-a-type-of-your-own": "../../guides/custom-types-and-database-features",
  "line-ends-in-a-text": "schema-basics#quebras-de-linha-em-um-texto",
  "list": "references-and-collections#list",
  "list-with-an-index": "references-and-collections#list-com-um-index",
  "localdatetime": "../../guides/types-and-constraints",
  "map": "references-and-collections#map",
  "member-syntax": "schema-basics#sintaxe-de-membro",
  "module": "schema-basics#módulo",
  "names-across-files-and-modules": "schema-basics#nomes-entre-arquivos-e-módulos",
  "names-for-types-and-shared-members": "../../guides/types-and-constraints",
  "on-sqlite": "../../guides/custom-types-and-database-features",
  "one-database-only": "../../guides/types-and-constraints",
  "owner": "references-and-collections#owner",
  "partial-unique-indexes": "../../guides/types-and-constraints",
  "primary-keys-and-concurrency": "schema-basics#chaves-primárias-e-concorrência",
  "read-from-an-entity": "references-and-collections#lidas-de-uma-entidade",
  "references": "references-and-collections#referências",
  "references-that-share-members-of-the-owner": "references-and-collections#referências-que-compartilham-membros-do-dono",
  "references-to-a-composite-key": "references-and-collections#referências-a-uma-chave-composta",
  "same-names-in-several-modules": "schema-basics#nomes-iguais-em-vários-módulos",
  "session-values-and-policies": "schema-basics#valores-de-sessão-e-policies",
  "set": "references-and-collections#set",
  "table-names-on-sqlite": "../../guides/custom-types-and-database-features",
  "tables-the-build-refuses": "../../guides/types-and-constraints",
  "texts-in-an-annotation": "../../guides/types-and-constraints",
  "types-of-your-own-in-c": "../../guides/custom-types-and-database-features",
  "value-types": "schema-basics#tipos-de-valor",
  "values-stored-by-earlier-versions": "../../guides/types-and-constraints",
  "values-that-the-database-or-the-schema-fills": "schema-basics#valores-que-o-banco-de-dados-ou-o-schema-preenchem",
  "what-is-refused": "../../guides/custom-types-and-database-features",
  "what-only-postgresql-has": "../../guides/types-and-constraints",
  "what-your-type-has-to-do": "../../guides/custom-types-and-database-features",
  "where-the-type-is-used": "../../guides/custom-types-and-database-features"
};

onMounted(() => redirectFromHash(anchors));
</script>

# Guia do schema em GoodbQL

Este guia foi dividido em páginas por assunto, na ordem de aprendizado:

- [Fundamentos do schema](schema-basics.md) — Como os arquivos `.goql` são estruturados: módulos, entidades, membros, tipos de valor nativos, chaves primárias, tokens de concorrência e valores padrão preenchidos pelo schema.
- [Tipos, constraints e índices](../../guides/types-and-constraints.md) (em inglês) — Annotations, check constraints, índices, tipos de data e hora, decimal, JSON e binários, além das declarações reutilizáveis `alias`, `scalar`, `trait` e `abstract entity`.
- [Referências e coleções](references-and-collections.md) — Referências para um, regras de exclusão de chave estrangeira, chaves compostas e com membros compartilhados, coleções de entidades, coleções de valores e tabelas de coleção.
- [Tipos em C# e recursos do banco](../../guides/custom-types-and-database-features.md) — Mapeamento de tipos do C# com `@csharp`, nomes do banco e de colunas, tipos de coluna do PostgreSQL, schemas exclusivos do PostgreSQL, entidades externas, funções do banco de dados e extensões do PostgreSQL.
