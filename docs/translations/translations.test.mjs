import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { checkTranslations, dropStaleRecords, recordTranslation } from './translations.mjs';

const ENGLISH = '# Title\n\nText.\n\n```sh\nrun it\n```\n';
const PORTUGUESE = '# Título\n\nTexto.\n\n```sh\nrun it\n```\n';

let docs;

beforeEach(() => {
  docs = mkdtempSync(join(tmpdir(), 'translations-'));
  mkdirSync(join(docs, 'pt'));
  write('page.md', ENGLISH);
  write('pt/page.md', PORTUGUESE);
  recordTranslation(docs, 'page.md');
});

afterEach(() => rmSync(docs, { recursive: true }));

function write(page, text) {
  writeFileSync(join(docs, page), text);
}

function findings() {
  const { errors, warnings } = checkTranslations(docs);

  return {
    errors: errors.map(({ page, message }) => `${page} ${message}`),
    warnings: warnings.map(({ page, message }) => `${page} ${message}`),
  };
}

test('a recorded translation with the same code has no findings', () => {
  assert.deepEqual(findings(), { errors: [], warnings: [] });
});

test('a changed English text is a warning that names the page', () => {
  write('page.md', ENGLISH.replace('Text.', 'Other text.'));

  assert.deepEqual(findings(), {
    errors: [],
    warnings: ['pt/page.md is out of date: page.md changed after it was translated'],
  });
});

test('a changed English code block is only a warning, as the translation did not move', () => {
  write('page.md', ENGLISH.replace('run it', 'run that'));

  assert.equal(findings().errors.length, 0);
  assert.equal(findings().warnings.length, 1);
});

test('a code block that the translation changed is an error', () => {
  write('pt/page.md', PORTUGUESE.replace('run it', 'rode'));

  assert.deepEqual(findings().errors, ['pt/page.md code block 1 differs (compared with page.md)']);
});

test('a code block that the translation changed is an error when the page is out of date too', () => {
  write('page.md', ENGLISH.replace('Text.', 'Other text.'));
  write('pt/page.md', PORTUGUESE.replace('```sh', '```bash'));

  assert.equal(findings().errors.length, 1);
});

test('a missing code block is an error', () => {
  write('pt/page.md', '# Título\n');

  assert.deepEqual(findings().errors, ['pt/page.md has 0 code blocks and not 1 (compared with page.md)']);
});

test('a translation needs an English page and a record', () => {
  write('pt/alone.md', 'a');
  write('other.md', 'b');
  write('pt/other.md', 'b');

  const [alone, other] = findings().errors;

  assert.match(alone, /^pt\/alone\.md has no English page alone\.md: if it was renamed, move this page/);
  assert.match(other, /^pt\/other\.md is not in pt\/translations\.json: .*npm run record -- other\.md/);
});

test('a record without a translation is an error', () => {
  rmSync(join(docs, 'pt/page.md'));

  assert.match(findings().errors[0], /^pt\/translations\.json records page\.md.*rename the key.*npm run record/);
});

test('nothing is recorded while the code differs', () => {
  write('pt/page.md', '# Título\n');

  assert.throws(() => recordTranslation(docs, 'page.md'), /nothing was recorded/);
});

test('record drops the records of pages that are gone, in either language', () => {
  write('gone.md', 'a');
  write('pt/gone.md', 'a');
  recordTranslation(docs, 'gone.md');
  rmSync(join(docs, 'gone.md'));
  rmSync(join(docs, 'pt/page.md'));

  assert.deepEqual(dropStaleRecords(docs), ['gone.md', 'page.md']);
  assert.deepEqual(dropStaleRecords(docs), []);
});

test('a renamed page keeps its record when the translation and the key move with it', () => {
  renameSync(join(docs, 'page.md'), join(docs, 'renamed.md'));
  renameSync(join(docs, 'pt/page.md'), join(docs, 'pt/renamed.md'));
  const manifest = join(docs, 'pt/translations.json');
  writeFileSync(manifest, readFileSync(manifest, 'utf8').replace('"page.md"', '"renamed.md"'));

  assert.deepEqual(findings(), { errors: [], warnings: [] });
});

test('a link to an English page that has a translation is a warning', () => {
  write('other.md', 'a');
  write('pt/other.md', 'a');
  recordTranslation(docs, 'other.md');
  write('pt/page.md', `${PORTUGUESE}\n[a](../other.md#x) [b](other.md) [c](../missing.md) [d](/other) [e](../other.html)\n`);

  const warning = 'pt/page.md links to the English other.md, which has a translation: link to pt/other.md';

  assert.deepEqual(findings(), {
    errors: [],
    warnings: [warning, warning, warning],
  });
});
