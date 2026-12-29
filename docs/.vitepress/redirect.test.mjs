import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import MarkdownIt from 'markdown-it';
import { githubAnchor } from './markdown-links.mjs';
import { redirectTarget } from './redirect.mjs';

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

test('redirects known anchors, supports renamed fragments, and ignores prototype keys and malformed hashes', () => {
  const anchors = {
    indexes: 'types-and-constraints',
    'names-1': 'advanced-units#unit-names',
    text: 'queries#text-1',
  };

  assert.equal(redirectTarget('#indexes', anchors), './types-and-constraints.html#indexes');
  assert.equal(redirectTarget('#names-1', anchors), './advanced-units.html#unit-names');
  assert.equal(redirectTarget('#text', anchors), './queries.html#text-1');
  assert.equal(redirectTarget('#toString', anchors), null);
  assert.equal(redirectTarget('#constructor', anchors), null);
  assert.equal(redirectTarget('#%E0%A4%A', anchors), null);
  assert.equal(redirectTarget('', anchors), null);
  assert.equal(redirectTarget('#unknown', anchors), null);
});

for (const stub of ['goodbql-schema.md', 'queries-and-mutations.md']) {
  test(`${stub}: every redirect entry points at an existing page and heading`, () => {
    const content = readFileSync(join(docs, 'guides', stub), 'utf8');
    const match = content.match(/const anchors = (\{[\s\S]*?\});/);
    assert.ok(match, `expected anchors map in docs/guides/${stub}`);

    const anchors = JSON.parse(match[1]);
    const headingsByPage = new Map();
    const broken = [];

    for (const [oldAnchor, entry] of Object.entries(anchors)) {
      const [page, explicitFragment] = entry.split('#');
      const targetFile = join(docs, 'guides', `${page}.md`);
      const fragment = explicitFragment ?? oldAnchor;

      if (!existsSync(targetFile)) {
        broken.push(`${oldAnchor} -> missing page guides/${page}.md`);
        continue;
      }

      if (!headingsByPage.has(page)) {
        headingsByPage.set(page, headingsOf(targetFile));
      }

      if (!headingsByPage.get(page).has(fragment)) {
        broken.push(`${oldAnchor} -> missing anchor #${fragment} in guides/${page}.md`);
      }
    }

    assert.deepEqual(broken, []);
  });
}
