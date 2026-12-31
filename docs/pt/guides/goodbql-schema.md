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
  "annotations": "types-and-constraints#annotations",
  "assigned-values": "types-and-constraints#valores-atribuídos",
  "bag": "references-and-collections#bag",
  "bytes": "types-and-constraints#bytes",
  "check-constraints": "types-and-constraints#check-constraints",
  "checks-written-in-sql": "types-and-constraints#checks-escritos-em-sql",
  "collections": "references-and-collections#coleções",
  "collections-of-values": "references-and-collections#coleções-de-valores",
  "collections-with-a-table-of-their-own": "references-and-collections#coleções-com-tabela-própria",
  "column-order": "custom-types-and-database-features#ordem-das-colunas",
  "column-types": "custom-types-and-database-features#tipos-de-coluna",
  "column-types-of-a-function": "custom-types-and-database-features#tipos-de-coluna-de-uma-função",
  "comments": "schema-basics#comentários",
  "constraint-names": "types-and-constraints#nomes-de-constraints",
  "creating-the-function": "custom-types-and-database-features#criando-a-função",
  "current-sample": "schema-basics#exemplo-atual",
  "database-names": "custom-types-and-database-features#nomes-no-banco",
  "databases-created-by-earlier-versions": "custom-types-and-database-features#bancos-criados-por-versões-anteriores",
  "databases-created-by-earlier-versions-and-changing-delete-rules": "references-and-collections#bancos-criados-por-versões-anteriores-e-mudança-de-regras-de-exclusão",
  "datetime": "types-and-constraints#datetime",
  "decimal": "types-and-constraints#decimal",
  "entity": "schema-basics#entidade",
  "extensions-of-postgresql": "custom-types-and-database-features#extensões-do-postgresql",
  "external-entities": "custom-types-and-database-features#entidades-externas",
  "foreign-keys": "references-and-collections#chaves-estrangeiras",
  "from-the-earlier-syntax": "types-and-constraints#da-sintaxe-anterior",
  "functions-of-the-database": "custom-types-and-database-features#funções-do-banco-de-dados",
  "indexes": "types-and-constraints#índices",
  "json": "types-and-constraints#json",
  "keys-of-a-type-of-your-own": "custom-types-and-database-features#chaves-de-um-tipo-próprio",
  "line-ends-in-a-text": "schema-basics#quebras-de-linha-em-um-texto",
  "list": "references-and-collections#list",
  "list-with-an-index": "references-and-collections#list-com-um-index",
  "localdatetime": "types-and-constraints#localdatetime",
  "map": "references-and-collections#map",
  "member-syntax": "schema-basics#sintaxe-de-membro",
  "module": "schema-basics#módulo",
  "names-across-files-and-modules": "schema-basics#nomes-entre-arquivos-e-módulos",
  "names-for-types-and-shared-members": "types-and-constraints#nomes-para-tipos-e-membros-compartilhados",
  "on-sqlite": "custom-types-and-database-features#no-sqlite",
  "one-database-only": "types-and-constraints#um-banco-só",
  "owner": "references-and-collections#owner",
  "partial-unique-indexes": "types-and-constraints#índices-unique-parciais",
  "primary-keys-and-concurrency": "schema-basics#chaves-primárias-e-concorrência",
  "read-from-an-entity": "references-and-collections#lidas-de-uma-entidade",
  "references": "references-and-collections#referências",
  "references-that-share-members-of-the-owner": "references-and-collections#referências-que-compartilham-membros-do-dono",
  "references-to-a-composite-key": "references-and-collections#referências-a-uma-chave-composta",
  "same-names-in-several-modules": "schema-basics#nomes-iguais-em-vários-módulos",
  "session-values-and-policies": "schema-basics#valores-de-sessão-e-policies",
  "set": "references-and-collections#set",
  "table-names-on-sqlite": "custom-types-and-database-features#nomes-de-tabela-no-sqlite",
  "tables-the-build-refuses": "types-and-constraints#tabelas-que-o-build-recusa",
  "texts-in-an-annotation": "types-and-constraints#textos-em-uma-annotation",
  "types-of-your-own-in-c": "custom-types-and-database-features#tipos-próprios-em-c",
  "value-types": "schema-basics#tipos-de-valor",
  "values-stored-by-earlier-versions": "types-and-constraints#valores-gravados-por-versões-anteriores",
  "values-that-the-database-or-the-schema-fills": "schema-basics#valores-que-o-banco-de-dados-ou-o-schema-preenchem",
  "what-is-refused": "custom-types-and-database-features#o-que-é-recusado",
  "what-only-postgresql-has": "types-and-constraints#o-que-só-o-postgresql-tem",
  "what-your-type-has-to-do": "custom-types-and-database-features#o-que-o-seu-tipo-precisa-fazer",
  "where-the-type-is-used": "custom-types-and-database-features#onde-o-tipo-é-usado"
};

onMounted(() => redirectFromHash(anchors));
</script>

# Guia do schema em GoodbQL

Este guia foi dividido em páginas por assunto, na ordem de aprendizado:

- [Fundamentos do schema](schema-basics.md) — Como os arquivos `.goql` são estruturados: módulos, entidades, membros, tipos de valor nativos, chaves primárias, tokens de concorrência e valores padrão preenchidos pelo schema.
- [Tipos, constraints e índices](types-and-constraints.md) — Annotations, check constraints, índices, tipos de data e hora, decimal, JSON e binários, além das declarações reutilizáveis `alias`, `scalar`, `trait` e `abstract entity`.
- [Referências e coleções](references-and-collections.md) — Referências para uma única entidade, regras de exclusão de chave estrangeira, chaves compostas e com membros compartilhados, coleções de entidades, coleções de valores e tabelas de coleção.
- [Tipos em C# e recursos do banco](custom-types-and-database-features.md) — Mapeamento de tipos do C# com `@csharp`, nomes do banco e de colunas, tipos de coluna do PostgreSQL, schemas exclusivos do PostgreSQL, entidades e views externas, funções do banco de dados e extensões do PostgreSQL.
