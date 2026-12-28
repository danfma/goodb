import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { githubAnchor, outsideDocsUrl } from './markdown-links.mjs';

const repository = {
  repositoryRoot: fileURLToPath(new URL('../..', import.meta.url)),
  repositoryUrl: 'https://example.test/repo',
};

test('a link that leaves docs goes to the file on GitHub', () => {
  assert.equal(
    outsideDocsUrl('../../llms.txt', 'guides/migrations.md', repository),
    'https://example.test/repo/blob/main/llms.txt',
  );
});

test('the anchor stays and a folder is a tree', () => {
  assert.equal(
    outsideDocsUrl('../README.md#license', 'index.md', repository),
    'https://example.test/repo/blob/main/README.md#license',
  );

  assert.equal(outsideDocsUrl('../../tooling', 'pt/index.md', repository), 'https://example.test/repo/tree/main/tooling');
});

test('a name with a space or an accent is found on disk and stays encoded in the address', () => {
  const root = mkdtempSync(join(tmpdir(), 'links-'));
  writeFileSync(join(root, 'Uma ação.txt'), '');

  const url = outsideDocsUrl('../Uma%20a%C3%A7%C3%A3o.txt', 'index.md', { ...repository, repositoryRoot: root });
  rmSync(root, { recursive: true });

  assert.equal(url, 'https://example.test/repo/blob/main/Uma%20a%C3%A7%C3%A3o.txt');
});

test('links inside docs, to the web and to the same page are left alone', () => {
  for (const href of ['status.md', '../getting-started.md#install', 'https://example.test', '#install', '/status']) {
    assert.equal(outsideDocsUrl(href, 'guides/migrations.md', repository), null, href);
  }
});

test('a link to a file that the repository does not have is an error', () => {
  assert.throws(() => outsideDocsUrl('../nothing.txt', 'index.md', repository), /Dead link in docs\/index\.md/);
  assert.throws(() => outsideDocsUrl('../../../x', 'index.md', repository), /Dead link/);
});

test('an anchor is the one of GitHub', () => {
  assert.equal(githubAnchor('Several results without from'), 'several-results-without-from');
  assert.equal(githubAnchor('All or nothing: atomic'), 'all-or-nothing-atomic');
  assert.equal(githubAnchor('Sessão e transações (A.B)'), 'sessão-e-transações-ab');
});
