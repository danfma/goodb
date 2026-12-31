import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { entityRulesWithAt } from './entity-rules.mjs';
import { englishPages, LOCALE, translatedPages } from './pages.mjs';

const root = fileURLToPath(new URL('../..', import.meta.url));
const docs = join(root, 'docs');

test('a sentence that writes a rule of an entity with @ is found', () => {
  for (const sentence of [
    'A `@unique(…)` or `@check(…)` of an entity names a reference.',
    'and `@policy(tenant_id == session::tenant_id)` in front\nof an entity',
    'It takes no `@postgres::policy`, its own or inherited.',
    'A key is declared there, `@primary(order, line)`.',
    'or [`@index(writer, …)`](types.md#indexes) in front of the entity.',
    '- In front of an `entity`, `@index` names the members.',
    'In front of an entity only `@check` exists.',
    'and the same on `@unique(…, where:)`.',
    'ou `@index` antes da entidade.',
    '| Column |\n| --- |\n| `@unique(a, b)` |',
  ]) {
    assert.equal(entityRulesWithAt(sentence).length, 1, sentence);
  }
});

test('a member annotation, a code block and a table of earlier forms are let be', () => {
  for (const page of [
    'A `code: String @unique(name: "c")` and a `@check(level <= 5)` after the member, or `@postgres::index(using: "gin")`.',
    'Before an `entity` stands only `@table("authors")`.',
    '```goql\n@unique(a, b)\nentity E {}\n```',
    '| Wrong | Right |\n| --- | --- |\n| `rules { unique(code) }` / `@unique(a, b)` | `unique(a, b)` |',
    '| Earlier | Now |\n| --- | --- |\n| `@unique(a, b) entity E` | `unique(a, b)` |',
  ]) {
    assert.deepEqual(entityRulesWithAt(page), [], page);
  }
});

test('no page writes a rule of an entity with @', () => {
  const pages = [
    ...englishPages(docs).map((page) => `docs/${page}`),
    ...translatedPages(docs).map((page) => `docs/${LOCALE}/${page}`),
    ...englishPages(join(docs, 'diagnostics', 'examples')).map((page) => `docs/diagnostics/examples/${page}`),
    'README.md',
    'llms.txt',
  ];

  const findings = pages.flatMap((page) =>
    entityRulesWithAt(readFileSync(join(root, page), 'utf8')).map(({ line, text }) => `${page}:${line}: ${text.slice(0, 200)}`),
  );

  assert.deepEqual(findings, []);
});
