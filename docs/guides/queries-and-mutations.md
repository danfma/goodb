---
editLink: false
---

<script setup>
import { onMounted } from 'vue';

const anchors = {
  "a-forgotten-alias": "queries",
  "a-key-of-another-owner": "shapes-joins-and-subqueries",
  "a-reference-compared-with-its-key": "shapes-joins-and-subqueries",
  "a-shape-and-its-objects": "shapes-joins-and-subqueries",
  "aggregates": "shapes-joins-and-subqueries",
  "an-insert-from-a-list": "mutations",
  "arithmetic": "queries",
  "assigning-only-what-is-missing": "mutations",
  "choices": "queries",
  "collections-of-values": "advanced-units",
  "collections-with-a-table-of-their-own": "advanced-units",
  "computations-over-literals": "queries",
  "decimal": "queries",
  "functions-of-the-database": "advanced-units",
  "groups": "advanced-units",
  "into-a-type-of-your-own": "shapes-joins-and-subqueries",
  "is-there-one": "queries",
  "joins": "shapes-joins-and-subqueries",
  "let": "shapes-joins-and-subqueries",
  "lists-and-explicit-streams-stream-query": "queries",
  "literals-of-uuid-dates-times-and-json": "queries",
  "mutation": "mutations",
  "names": "queries",
  "names-1": "advanced-units#unit-names",
  "one-item-of-a-map": "advanced-units",
  "one-member-instead-of-an-object": "shapes-joins-and-subqueries",
  "optional-filters": "queries",
  "order": "queries",
  "paging": "queries",
  "parameters": "queries",
  "parameters-compared-with-values": "queries",
  "predicates": "queries",
  "projection-query": "queries",
  "queries-in-parentheses": "shapes-joins-and-subqueries",
  "query": "queries",
  "records-as-parameters": "mutations",
  "references-that-share-members": "shapes-joins-and-subqueries",
  "references-to-a-composite-key": "shapes-joins-and-subqueries",
  "removed-forms": "advanced-units",
  "returning": "mutations",
  "row-locks": "shapes-joins-and-subqueries",
  "several-commands-and-atomic": "mutations",
  "several-results-without-from": "shapes-joins-and-subqueries",
  "shape-query": "shapes-joins-and-subqueries",
  "sql-of-your-own": "advanced-units",
  "stdnow": "queries",
  "text": "queries",
  "the-key-of-a-reference": "shapes-joins-and-subqueries",
  "unit-names": "advanced-units",
  "upsert-matched-by--else": "mutations",
  "values-the-schema-fills": "mutations",
  "what-it-costs": "mutations",
  "what-may-meet-a-row-insert--matched-by--else": "mutations",
  "what-may-meet-none-update--matched-by--else-insert": "mutations",
  "what-the-method-gives": "mutations",
  "where-the-databases-differ": "queries",
  "with-value-flow": "mutations",
  "writing-a-missing-value": "mutations",
  "writing-over-a-filled-value": "mutations"
};

onMounted(() => {
  const hash = decodeURIComponent(window.location.hash.slice(1));
  const target = anchors[hash];
  if (target) {
    const [page, fragment] = target.split('#');
    window.location.replace(`./${page}.html#${encodeURIComponent(fragment ?? hash)}`);
  }
});
</script>

# Queries And Mutations

This guide was split into pages by subject, in learning order:

- [Queries](queries.md) — Reading data with `query` and `stream query`: aliases, parameters, projections, predicates, arithmetic, text operations, sorting, optional filters, and paging.
- [Shapes, Joins, And Subqueries](shapes-joins-and-subqueries.md) — Loading related entities with shapes, projecting into your own C# types with `into`, working with references and composite keys, joins, `let`, subqueries, aggregates, rowless queries, and row locks.
- [Mutations](mutations.md) — Writing data with `mutation`: `insert`, `update`, `delete`, missing values, schema-filled members, `returning`, upserts (`matched by … else`), record parameters, bulk list inserts, `atomic` blocks, and `with` bindings.
- [Groups, Collections, Functions, And Raw SQL](advanced-units.md) — Organizing units into groups, reading and updating value collections and collection tables, calling database functions, running raw SQL, and unit naming rules.
