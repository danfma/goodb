# Implementation Plan: Predicate Expressions

Spec: [spec.md](spec.md).

## Expression tree

`Goodb.SourceGeneration.Expressions`, equatable records, every node with a `LocationInfo` (FR-020):

| Node | Meaning |
|---|---|
| `LogicalExpression(And/Or, left, right)` | `&&`, `\|\|` |
| `NotExpression(operand)` | `!` |
| `GroupedExpression(inner)` | authored parentheses, kept so `check` SQL does not change (SC-004) |
| `ComparisonExpression(left, operator, right)` | `== != < <= > >=` |
| `NullTestExpression(operand, negated)` | `is null`, `is not null` |
| `MembershipExpression(operand, values, negated)` | `in`, `not in` |
| `NameExpression(segments)` | `a.writer.name`, a `check` member or a `with` binding |
| `ParameterExpression(name)` | a declared parameter, written by its name alone |
| `LiteralExpression(kind, text)` | string, number, boolean |

The tree says what was written, not what it means. A record replaces a node with `with`, so later phases can rewrite it.

## Place in the generator

- **Lexer**: `[`, `]`, escapes in text literals. `@name` is still read, to report it with the name to write.
- **Parser**: one `ExpressionParser` used by units (`where`) and schema (`check`).
  Precedence: `!`, comparison, `&&`, `||`. Comparisons do not chain; `!` takes a member or a parenthesized expression.
- **Validator**: resolves names (alias path, binding, parameter), assigns each operand a `GoodbType` and reports type errors at the node.
- **Navigation**: one `NavigationPath` type resolves `ref.ref.member`; the validators and both emitters use it.
- **SQL IR**: the tree is lowered to `SqlExpr`. Each comparison and `order by` term carries the type the comparison is made in,
  and each is written in one renderer method.
- **check**: written from the tree to the dialect-neutral text of today.
- **Conditional clauses** (FR-012, FR-017): the renderer splits a statement into fragments fixed at build time,
  each with the parameters that activate it. Generated code only appends fragments and numbers placeholders.
- **Paging** (FR-021): with a collection, the root is a derived table holding filters, order, skip and take.
- **Lists** (FR-009): `IParameterWriter.WriteList`; `= ANY($n)` on PostgreSQL, `json_each` on SQLite.
- **Writes through relationships**: conditions on the target's own columns stay in `WHERE`; the others go in one
  `EXISTS` correlated with the target row, with the joins of the rule below.

## Decisions

- Generated locals are prefixed `__`; parameters may not start with `__`; C# keywords are escaped.
- A join is `LEFT` when its reference or one above it is optional, so `||` and `is null` never drop a row; a required
  chain is `INNER`, which the foreign key makes equivalent.
- List parameters are written `ids: List<Uuid>` and generate `IReadOnlyList<T>`.
- A mutation takes no `optional` parameter at all: none of its clauses would honour it.
- Text literals in units decode `\" \\ \n \r \t`; schema literals stay verbatim apart from `\"` (SC-004).

## Phases

Each one builds, passes all tests and is pushed.

- **P-A** syntax: `from x in S`, `ascending`/`descending`, repeated `where`, parameter order, safe names.
- **P-B** expression tree for `where` and `check`, located type errors.
- **P-C** `where … when name`; ORM040 removed.
- **P-D** `skip`/`take`.
- **P-E** `in`/`not in`.
- **P-F** composed predicates and relationships in `update`/`delete`; ORM042 removed.
