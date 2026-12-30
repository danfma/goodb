import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import MarkdownIt from 'markdown-it';
import { githubAnchor } from './markdown-links.mjs';
import { pageRedirectTarget, redirectTarget } from './redirect.mjs';
import { REDIRECT_STUBS } from './sidebar.mjs';

const docs = fileURLToPath(new URL('..', import.meta.url));
const parser = new MarkdownIt({ html: true });

function headingsOf(pagePath) {
  const tokens = parser.parse(readFileSync(pagePath, 'utf8').replaceAll('\r\n', '\n'), {});
  const counts = new Map();
  const anchors = new Set();

  for (let i = 0; i < tokens.length; i += 1) {
    if (tokens[i].type !== 'heading_open') {
      continue;
    }

    const text = tokens[i + 1].children
      .filter((t) => t.type === 'text' || t.type === 'code_inline')
      .map((t) => t.content)
      .join('');

    const base = githubAnchor(text);
    const seen = counts.get(base) ?? 0;
    counts.set(base, seen + 1);
    anchors.add(seen === 0 ? base : `${base}-${seen}`);
  }

  return anchors;
}

test('redirects known anchors, supports renamed fragments and parent paths, and ignores malformed hashes', () => {
  const anchors = {
    indexes: 'types-and-constraints',
    'names-1': 'advanced-units#unit-names',
    text: 'queries#text-1',
    'packing-from-sources': '../contributing/index#packing-from-sources',
  };

  assert.equal(redirectTarget('#indexes', anchors), './types-and-constraints.html#indexes');
  assert.equal(redirectTarget('#names-1', anchors), './advanced-units.html#unit-names');
  assert.equal(redirectTarget('#text', anchors), './queries.html#text-1');
  assert.equal(
    redirectTarget('#packing-from-sources', anchors),
    '../contributing/index.html#packing-from-sources',
  );
  assert.equal(redirectTarget('#toString', anchors), null);
  assert.equal(redirectTarget('#constructor', anchors), null);
  assert.equal(redirectTarget('#%E0%A4%A', anchors), null);
  assert.equal(redirectTarget('', anchors), null);
  assert.equal(redirectTarget('#unknown', anchors), null);
});

test('pageRedirectTarget preserves valid fragments and falls back cleanly on empty or malformed hashes', () => {
  assert.equal(pageRedirectTarget('./contributing/architecture.html', ''), './contributing/architecture.html');
  assert.equal(pageRedirectTarget('./contributing/architecture.html', '#'), './contributing/architecture.html');
  assert.equal(
    pageRedirectTarget('./contributing/architecture.html', '#component-map'),
    './contributing/architecture.html#component-map',
  );
  assert.equal(
    pageRedirectTarget('./contributing/architecture.html', '#%E0%A4%A'),
    './contributing/architecture.html',
  );
});

for (const stub of ['guides/goodbql-schema.md', 'guides/queries-and-mutations.md', 'getting-started.md', 'pt/getting-started.md']) {
  test(`${stub}: every anchor redirect entry points at an existing page and heading`, () => {
    const file = join(docs, stub);
    const content = readFileSync(file, 'utf8');
    const match = content.match(/const anchors = (\{[\s\S]*?\});/);
    assert.ok(match, `expected anchors map in docs/${stub}`);

    const anchors = JSON.parse(match[1]);
    const entries = Object.entries(anchors);
    assert.ok(entries.length > 0, `expected non-empty anchors map in docs/${stub}`);

    const headingsByPage = new Map();
    const broken = [];

    for (const [oldAnchor, entry] of entries) {
      const [page, explicitFragment] = entry.split('#');
      const targetFile = join(dirname(file), `${page}.md`);
      const fragment = explicitFragment ?? oldAnchor;

      if (!existsSync(targetFile)) {
        broken.push(`${oldAnchor} -> missing page ${targetFile}`);
        continue;
      }

      if (!headingsByPage.has(targetFile)) {
        headingsByPage.set(targetFile, headingsOf(targetFile));
      }

      if (!headingsByPage.get(targetFile).has(fragment)) {
        broken.push(`${oldAnchor} -> missing anchor #${fragment} in ${targetFile}`);
      }
    }

    assert.deepEqual(broken, []);
  });
}

for (const stub of REDIRECT_STUBS.filter((page) => !page.startsWith('guides/'))) {
  test(`${stub}: page redirect stub points at an existing page in docs/contributing/`, () => {
    const content = readFileSync(join(docs, stub), 'utf8');
    const match = content.match(/redirectToPage\('([^']+)'\)/);
    assert.ok(match, `expected redirectToPage(...) in docs/${stub}`);

    const targetMd = join(docs, match[1].replace(/^\.\//, '').replace(/\.html$/, '.md'));
    assert.ok(existsSync(targetMd), `missing redirect target ${targetMd}`);
  });
}

test('every redirect stub opts out of local search', () => {
  for (const stub of [...REDIRECT_STUBS, 'benchmarks/[version].md']) {
    const content = readFileSync(join(docs, stub), 'utf8');
    assert.match(content, /^---\n[\s\S]*?\bsearch:\s*false\b[\s\S]*?\n---/, `expected search: false in docs/${stub}`);
  }
});
