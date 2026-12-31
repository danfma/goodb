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
  "a-schema-that-runs-on-postgresql-alone": "custom-types-and-database-features#um-schema-que-roda-só-no-postgresql",
  "the-databases-of-a-project": "custom-types-and-database-features#os-bancos-de-um-projeto",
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
  "column-order": "custom-types-and-database-features#ordem-das-colunas",
  "column-types": "custom-types-and-database-features#tipos-de-coluna",
  "column-types-of-a-function": "custom-types-and-database-features#tipos-de-coluna-de-uma-função",
  "comments": "schema-basics#comentários",
  "constraint-names": "../../guides/types-and-constraints",
  "creating-the-function": "custom-types-and-database-features#criando-a-função",
  "current-sample": "schema-basics#exemplo-atual",
  "database-names": "custom-types-and-database-features#nomes-no-banco",
  "databases-created-by-earlier-versions": "custom-types-and-database-features#bancos-criados-por-versões-anteriores",
  "databases-created-by-earlier-versions-and-changing-delete-rules": "references-and-collections#bancos-criados-por-versões-anteriores-e-mudança-de-regras-de-exclusão",
  "datetime": "../../guides/types-and-constraints",
  "decimal": "../../guides/types-and-constraints",
  "entity": "schema-basics#entidade",
  "extensions-of-postgresql": "custom-types-and-database-features#extensões-do-postgresql",
  "external-entities": "custom-types-and-database-features#entidades-externas",
  "foreign-keys": "references-and-collections#chaves-estrangeiras",
  "from-the-earlier-syntax": "../../guides/types-and-constraints",
  "functions-of-the-database": "custom-types-and-database-features#funções-do-banco-de-dados",
  "indexes": "../../guides/types-and-constraints",
  "json": "../../guides/types-and-constraints",
  "keys-of-a-type-of-your-own": "custom-types-and-database-features#chaves-de-um-tipo-próprio",
  "line-ends-in-a-text": "schema-basics#quebras-de-linha-em-um-texto",
  "list": "references-and-collections#list",
  "list-with-an-index": "references-and-collections#list-com-um-index",
  "localdatetime": "../../guides/types-and-constraints",
  "map": "references-and-collections#map",
  "member-syntax": "schema-basics#sintaxe-de-membro",
  "module": "schema-basics#módulo",
  "names-across-files-and-modules": "schema-basics#nomes-entre-arquivos-e-módulos",
  "names-for-types-and-shared-members": "../../guides/types-and-constraints",
  "on-sqlite": "custom-types-and-database-features#no-sqlite",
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
  "table-names-on-sqlite": "custom-types-and-database-features#nomes-de-tabela-no-sqlite",
  "tables-the-build-refuses": "../../guides/types-and-constraints",
  "texts-in-an-annotation": "../../guides/types-and-constraints",
  "types-of-your-own-in-c": "custom-types-and-database-features#tipos-próprios-em-c",
  "value-types": "schema-basics#tipos-de-valor",
  "values-stored-by-earlier-versions": "../../guides/types-and-constraints",
  "values-that-the-database-or-the-schema-fills": "schema-basics#valores-que-o-banco-de-dados-ou-o-schema-preenchem",
  "what-is-refused": "custom-types-and-database-features#o-que-é-recusado",
  "what-only-postgresql-has": "../../guides/types-and-constraints",
  "what-your-type-has-to-do": "custom-types-and-database-features#o-que-o-seu-tipo-precisa-fazer",
  "where-the-type-is-used": "custom-types-and-database-features#onde-o-tipo-é-usado"
};

onMounted(() => redirectFromHash(anchors));
</script>

# Guia do schema em GoodbQL

Este guia foi dividido em páginas por assunto, na ordem de aprendizado:

- [Fundamentos do schema](schema-basics.md) — Como os arquivos `.goql` são estruturados: módulos, entidades, membros, tipos de valor nativos, chaves primárias, tokens de concorrência e valores padrão preenchidos pelo schema.
- [Tipos, constraints e índices](../../guides/types-and-constraints.md) (em inglês) — Annotations, check constraints, índices, tipos de data e hora, decimal, JSON e binários, além das declarações reutilizáveis `alias`, `scalar`, `trait` e `abstract entity`.
- [Referências e coleções](references-and-collections.md) — Referências para uma única entidade, regras de exclusão de chave estrangeira, chaves compostas e com membros compartilhados, coleções de entidades, coleções de valores e tabelas de coleção.
- [Tipos em C# e recursos do banco](custom-types-and-database-features.md) — Mapeamento de tipos do C# com `@csharp`, nomes do banco e de colunas, tipos de coluna do PostgreSQL, schemas exclusivos do PostgreSQL, entidades externas, funções do banco de dados e extensões do PostgreSQL.
