import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { brokenLinks, checkBuiltSite } from './built-links.mjs';

test('a link to a missing page or anchor is broken, and no other', () => {
  const dist = mkdtempSync(join(tmpdir(), 'dist-'));
  try {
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

    assert.deepEqual(
      broken.map(({ href, reason }) => `${href} ${reason}`),
      ['./b.html no such page', '/index.html#gone no such anchor', '#gone no such anchor'],
    );
  } finally {
    rmSync(dist, { recursive: true, force: true });
  }
});

test('under base /goodb/, verifies links, assets, both languages, and local search indexes', () => {
  const dist = mkdtempSync(join(tmpdir(), 'dist-base-'));
  try {
    mkdirSync(join(dist, 'assets/chunks'), { recursive: true });
    mkdirSync(join(dist, 'guides'), { recursive: true });
    mkdirSync(join(dist, 'pt'), { recursive: true });

    writeFileSync(join(dist, 'assets/style.css'), 'body{}');
    writeFileSync(join(dist, 'assets/app.js'), 'console.log(1);');

    writeFileSync(
      join(dist, 'index.html'),
      [
        '<link rel="stylesheet" href="/goodb/assets/style.css">',
        '<script type="module" src="/goodb/assets/app.js"></script>',
        '<h1 id="home">Goodb</h1>',
        '<a href="/goodb/pt/">Português</a>',
        '<a href="/goodb/guides/a.html#part">Guide</a>',
      ].join(''),
    );

    writeFileSync(join(dist, 'guides/a.html'), '<h2 id="part">Part</h2><a href="/goodb/">Home</a>');
    writeFileSync(
      join(dist, 'pt/index.html'),
      '<h1 id="inicio">Início</h1><a href="/goodb/">English</a><a href="/goodb/pt/">PT</a>',
    );

    const rootIndex = JSON.stringify({
      documentIds: { '0': '/goodb/index.html#home', '1': '/goodb/guides/a.html#part' },
    });
    const ptIndex = JSON.stringify({
      documentIds: { '0': '/goodb/pt/index.html#inicio' },
    });

    writeFileSync(
      join(dist, 'assets/chunks/@localSearchIndexroot.abc123.js'),
      `const e='${rootIndex}';export{e as default};`,
    );
    writeFileSync(
      join(dist, 'assets/chunks/@localSearchIndexpt.def456.js'),
      `const e='${ptIndex}';export{e as default};`,
    );

    const report = checkBuiltSite(dist, { base: '/goodb/' });
    assert.deepEqual(report.broken, []);
    assert.equal(report.pages, 3);
    assert.equal(report.assets, 2);
    assert.equal(report.searchDocs, 3);
  } finally {
    rmSync(dist, { recursive: true, force: true });
  }
});

test('flags links, assets, and search entries that escape base /goodb/ or miss files', () => {
  const dist = mkdtempSync(join(tmpdir(), 'dist-bad-base-'));
  try {
    mkdirSync(join(dist, 'assets/chunks'), { recursive: true });
    mkdirSync(join(dist, 'pt'), { recursive: true });

    writeFileSync(
      join(dist, 'index.html'),
      [
        '<link rel="stylesheet" href="/assets/style.css">',
        '<script src="/goodb/assets/missing.js"></script>',
        '<a href="/pt/">wrong base link</a>',
        '<a href="/goodb/pt/">PT</a>',
      ].join(''),
    );

    writeFileSync(join(dist, 'pt/index.html'), '<a href="/goodb/">EN</a>');

    const badRootIndex = JSON.stringify({
      documentIds: { '0': '/index.html' },
    });

    writeFileSync(
      join(dist, 'assets/chunks/@localSearchIndexroot.abc.js'),
      `const e='${badRootIndex}';export{e as default};`,
    );

    const report = checkBuiltSite(dist, { base: '/goodb/' });
    const summary = report.broken.map(({ href, reason }) => `${href}: ${reason}`);

    assert.ok(summary.includes('/pt/: outside base /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('/assets/style.css: outside base /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('/goodb/assets/missing.js: no such asset'), summary.join('\n'));
    assert.ok(summary.includes('/index.html: search entry outside /goodb/'), summary.join('\n'));
    assert.ok(
      summary.includes('@localSearchIndexpt: missing local search index for locale "pt"'),
      summary.join('\n'),
    );
  } finally {
    rmSync(dist, { recursive: true, force: true });
  }
});
