import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { brokenLinks } from './built-links.mjs';

test('a link to a missing page or anchor is broken, and no other', () => {
  const dist = mkdtempSync(join(tmpdir(), 'dist-'));
  mkdirSync(join(dist, 'guides'));
  writeFileSync(join(dist, 'index.html'), '<h2 id="sessão">a</h2><a href="/guides/a.html#here">a</a>');

  writeFileSync(
    join(dist, 'guides/a.html'),
    [
      '<h2 id="here">a</h2>',
      '<a href="#here">same page</a>',
      '<a class="x" href="../index.html#sess%C3%A3o">encoded</a>',
      '<a href="/">home</a>',
      '<a href="https://example.test/#x">web</a>',
      '<a href="./b.html">no page</a>',
      '<a href="/index.html#gone">no anchor</a>',
      '<a href="#gone">no anchor here</a>',
    ].join(''),
  );

  const { broken } = brokenLinks(dist);
  rmSync(dist, { recursive: true });

  assert.deepEqual(
    broken.map(({ href, reason }) => `${href} ${reason}`),
    ['./b.html no such page', '/index.html#gone no such anchor', '#gone no such anchor'],
  );
});
