---
editLink: false
---

<script setup>
import { onMounted } from 'vue';

const anchors = {
  "a-default-that-a-function-gives": "schema-basics",
  "a-key-names-every-column-it-has": "references-and-collections",
  "a-schema-that-runs-on-postgresql-alone": "custom-types-and-database-features",
  "a-uuid-of-version-7": "schema-basics",
  "annotations": "types-and-constraints",
  "assigned-values": "types-and-constraints",
  "bag": "references-and-collections",
  "bytes": "types-and-constraints",
  "check-constraints": "types-and-constraints",
  "checks-written-in-sql": "types-and-constraints",
  "collections": "references-and-collections",
  "collections-of-values": "references-and-collections",
  "collections-with-a-table-of-their-own": "references-and-collections",
  "column-order": "custom-types-and-database-features",
  "column-types": "custom-types-and-database-features",
  "column-types-of-a-function": "custom-types-and-database-features",
  "comments": "schema-basics",
  "constraint-names": "types-and-constraints",
  "creating-the-function": "custom-types-and-database-features",
  "current-sample": "schema-basics",
  "database-names": "custom-types-and-database-features",
  "databases-created-by-earlier-versions": "custom-types-and-database-features",
  "databases-created-by-earlier-versions-and-changing-delete-rules": "references-and-collections",
  "datetime": "types-and-constraints",
  "decimal": "types-and-constraints",
  "entity": "schema-basics",
  "extensions-of-postgresql": "custom-types-and-database-features",
  "external-entities": "custom-types-and-database-features",
  "foreign-keys": "references-and-collections",
  "from-the-earlier-syntax": "types-and-constraints",
  "functions-of-the-database": "custom-types-and-database-features",
  "indexes": "types-and-constraints",
  "json": "types-and-constraints",
  "keys-of-a-type-of-your-own": "custom-types-and-database-features",
  "line-ends-in-a-text": "schema-basics",
  "list": "references-and-collections",
  "list-with-an-index": "references-and-collections",
  "localdatetime": "types-and-constraints",
  "map": "references-and-collections",
  "member-syntax": "schema-basics",
  "module": "schema-basics",
  "names-across-files-and-modules": "schema-basics",
  "names-for-types-and-shared-members": "types-and-constraints",
  "on-sqlite": "custom-types-and-database-features",
  "one-database-only": "types-and-constraints",
  "owner": "references-and-collections",
  "partial-unique-indexes": "types-and-constraints",
  "primary-keys-and-concurrency": "schema-basics",
  "read-from-an-entity": "references-and-collections",
  "references": "references-and-collections",
  "references-that-share-members-of-the-owner": "references-and-collections",
  "references-to-a-composite-key": "references-and-collections",
  "same-names-in-several-modules": "schema-basics",
  "session-values-and-policies": "schema-basics",
  "set": "references-and-collections",
  "table-names-on-sqlite": "custom-types-and-database-features",
  "tables-the-build-refuses": "types-and-constraints",
  "texts-in-an-annotation": "types-and-constraints",
  "types-of-your-own-in-c": "custom-types-and-database-features",
  "value-types": "schema-basics",
  "values-stored-by-earlier-versions": "types-and-constraints",
  "values-that-the-database-or-the-schema-fills": "schema-basics",
  "what-is-refused": "custom-types-and-database-features",
  "what-only-postgresql-has": "types-and-constraints",
  "what-your-type-has-to-do": "custom-types-and-database-features",
  "where-the-type-is-used": "custom-types-and-database-features"
};

onMounted(() => {
  const hash = decodeURIComponent(window.location.hash.slice(1));
  const target = anchors[hash];
  if (target) {
    window.location.replace(`./${target}.html#${encodeURIComponent(hash)}`);
  }
});
</script>

# GoodbQL Schema Guide

This guide was split into pages by subject, in learning order:

- [Schema Basics](schema-basics.md) — How `.goql` files are structured: modules, entities, members, built-in value types, primary keys, concurrency tokens, and schema-filled defaults.
- [Types, Constraints, And Indexes](types-and-constraints.md) — Annotations, check constraints, indexes, date/time, decimal, JSON, and binary types, plus reusable `alias`, `scalar`, `trait`, and `abstract entity` declarations.
- [References And Collections](references-and-collections.md) — To-one references, foreign-key delete rules, composite and shared-member keys, entity collections, value collections, and collection tables.
- [Custom Types And Database Features](custom-types-and-database-features.md) — Mapping C# types with `@csharp`, database and column names, PostgreSQL column types, PostgreSQL-only schemas, external entities, database functions, and PostgreSQL extensions.
