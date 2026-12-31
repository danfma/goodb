---
editLink: false
search: false
---

<script setup>
import { onMounted } from 'vue';
import { redirectFromHash } from '../../.vitepress/redirect.mjs';

const anchors = {
  "a-forgotten-alias": "queries#um-alias-esquecido",
  "a-key-of-another-owner": "../../guides/shapes-joins-and-subqueries",
  "a-reference-compared-with-its-key": "../../guides/shapes-joins-and-subqueries",
  "a-shape-and-its-objects": "../../guides/shapes-joins-and-subqueries",
  "aggregates": "../../guides/shapes-joins-and-subqueries",
  "an-insert-from-a-list": "mutations#um-insert-a-partir-de-uma-lista",
  "arithmetic": "queries#aritmética",
  "assigning-only-what-is-missing": "mutations#atribuindo-só-o-que-está-faltando",
  "choices": "queries#escolhas",
  "collections-of-values": "advanced-units#coleções-de-valores",
  "collections-with-a-table-of-their-own": "advanced-units#coleções-com-tabela-própria",
  "computations-over-literals": "queries#cálculos-com-literais",
  "decimal": "queries#decimal",
  "functions-of-the-database": "advanced-units#funções-do-banco-de-dados",
  "groups": "advanced-units#grupos",
  "into-a-type-of-your-own": "../../guides/shapes-joins-and-subqueries",
  "is-there-one": "queries#existe-algum",
  "joins": "../../guides/shapes-joins-and-subqueries",
  "let": "../../guides/shapes-joins-and-subqueries",
  "lists-and-explicit-streams-stream-query": "queries#listas-e-streams-explícitos-stream-query",
  "literals-of-uuid-dates-times-and-json": "queries#literais-de-uuid-datas-horas-e-json",
  "mutation": "mutations#mutation",
  "names": "queries#nomes",
  "names-1": "advanced-units#unit-names",
  "one-item-of-a-map": "advanced-units#um-item-de-um-map",
  "one-member-instead-of-an-object": "../../guides/shapes-joins-and-subqueries",
  "optional-filters": "queries#filtros-opcionais",
  "order": "queries#ordenação",
  "paging": "queries#paginação",
  "parameters": "queries#parâmetros",
  "parameters-compared-with-values": "queries#parâmetros-comparados-com-valores",
  "predicates": "queries#predicados",
  "projection-query": "queries#query-de-projeção",
  "queries-in-parentheses": "../../guides/shapes-joins-and-subqueries",
  "query": "queries#query",
  "records-as-parameters": "mutations#records-como-parâmetros",
  "references-that-share-members": "../../guides/shapes-joins-and-subqueries",
  "references-to-a-composite-key": "../../guides/shapes-joins-and-subqueries",
  "removed-forms": "advanced-units#formas-removidas",
  "returning": "mutations#returning",
  "row-locks": "../../guides/shapes-joins-and-subqueries",
  "several-commands-and-atomic": "mutations#vários-comandos-e-atomic",
  "several-results-without-from": "../../guides/shapes-joins-and-subqueries",
  "shape-query": "../../guides/shapes-joins-and-subqueries",
  "sql-of-your-own": "advanced-units#sql-próprio",
  "stdnow": "queries#stdnow",
  "text": "queries#texto-1",
  "text-1": "queries#texto",
  "the-key-of-a-reference": "../../guides/shapes-joins-and-subqueries",
  "unit-names": "advanced-units#nomes-de-units",
  "upsert-matched-by--else": "mutations#upsert-matched-by--else",
  "values-the-schema-fills": "mutations#valores-que-o-schema-preenche",
  "what-it-costs": "mutations#quanto-custa",
  "what-may-meet-a-row-insert--matched-by--else": "mutations#o-que-pode-encontrar-uma-linha-insert--matched-by--else",
  "what-may-meet-none-update--matched-by--else-insert": "mutations#o-que-pode-não-encontrar-nenhuma-update--matched-by--else-insert",
  "what-the-method-gives": "mutations#o-que-o-método-retorna",
  "where-the-databases-differ": "queries#onde-os-bancos-diferem",
  "with-value-flow": "mutations#fluxo-de-valores-com-with",
  "writing-a-missing-value": "mutations#gravando-um-valor-ausente",
  "writing-over-a-filled-value": "mutations#sobrescrevendo-um-valor-preenchido"
};

onMounted(() => redirectFromHash(anchors));
</script>

# Queries e mutations

Este guia foi dividido em páginas por assunto, na ordem de aprendizado:

- [Queries](queries.md) — Leitura de dados com `query` e `stream query`: aliases, parâmetros, projeções, predicados, aritmética, operações com texto, ordenação, filtros opcionais e paginação.
- [Shapes, joins e subqueries](../../guides/shapes-joins-and-subqueries.md) (em inglês) — Carregamento de entidades relacionadas com shapes, projeção para os seus próprios tipos em C# com `into`, trabalho com referências e chaves compostas, joins, `let`, subqueries, agregações, queries sem linhas e locks de linha.
- [Mutations](mutations.md) — Escrita de dados com `mutation`: `insert`, `update`, `delete`, valores ausentes, membros preenchidos pelo schema, `returning`, upserts (`matched by … else`), parâmetros record, inserts de listas em massa, blocos `atomic` e bindings `with`.
- [Grupos, coleções, funções e SQL](advanced-units.md) — Organização de units em grupos, leitura e atualização de coleções de valores e tabelas de coleção, chamada de funções do banco de dados, execução de SQL puro e regras de nomes de units.
