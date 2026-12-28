import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { checkTranslations, codeBlocks, recordTranslation } from './translations.mjs';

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

  assert.deepEqual(findings().errors, [
    'pt/alone.md has no English page alone.md',
    'pt/other.md is not in pt/translations.json: run "npm run record -- other.md"',
  ]);
});

test('a record without a translation is an error', () => {
  rmSync(join(docs, 'pt/page.md'));

  assert.deepEqual(findings().errors, ['pt/translations.json records page.md, which has no translation']);
});

test('nothing is recorded while the code differs', () => {
  write('pt/page.md', '# Título\n');

  assert.throws(() => recordTranslation(docs, 'page.md'), /nothing was recorded/);
});

test('code blocks are read in lists and quotes, and a longer fence holds a shorter one', () => {
  const markdown = '- item\n\n  ```goql\n  a\n    b\n  ```\n\n> ~~~\n> c\n> ~~~\n\n````md\n```\nx\n```\n````\n';

  assert.deepEqual(codeBlocks(markdown), [
    { info: 'goql', content: 'a\n  b' },
    { info: '', content: 'c' },
    { info: 'md', content: '```\nx\n```' },
  ]);
});
