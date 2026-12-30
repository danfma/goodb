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

test('under base /goodb/, verifies links, assets, both languages, and local search indexes', async () => {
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
      `const e=${JSON.stringify(rootIndex)};export{e as default};`,
    );
    writeFileSync(
      join(dist, 'assets/chunks/@localSearchIndexpt.def456.js'),
      `const e=${JSON.stringify(ptIndex)};export{e as default};`,
    );

    const report = await checkBuiltSite(dist, { base: '/goodb/' });
    assert.deepEqual(report.broken, []);
    assert.equal(report.pages, 3);
    assert.equal(report.assets, 2);
    assert.equal(report.searchDocs, 3);
  } finally {
    rmSync(dist, { recursive: true, force: true });
  }
});

test('flags links, assets, directories, traversal, locales, and search entries that fail under /goodb/', async () => {
  const outer = mkdtempSync(join(tmpdir(), 'dist-bad-outer-'));
  const dist = join(outer, 'dist');
  try {
    mkdirSync(join(dist, 'assets/chunks'), { recursive: true });
    mkdirSync(join(dist, 'pt'), { recursive: true });
    writeFileSync(join(outer, 'secret.txt'), 'outside dist');

    writeFileSync(
      join(dist, 'index.html'),
      [
        '<h1 id="home">Home</h1>',
        '<link rel="stylesheet" href="/assets/style.css">',
        '<script src="/goodb/assets/missing.js"></script>',
        '<script src="/goodb/assets"></script>',
        '<a href="/pt/">wrong base link</a>',
        '<a href="/goodb/../secret.txt">escape base</a>',
        '<a href="../secret.txt">escape relative</a>',
        '<a href="/goodb/assets">bare dir</a>',
      ].join(''),
    );

    writeFileSync(join(dist, 'pt/index.html'), '<a href="/goodb/">EN</a>');

    const badRootIndex = JSON.stringify({
      documentIds: {
        '0': '/index.html',
        '1': '/goodb/missing.html',
        '2': '/goodb/index.html#no-such-anchor',
      },
    });

    writeFileSync(
      join(dist, 'assets/chunks/@localSearchIndexroot.abc.js'),
      `const e=${JSON.stringify(badRootIndex)};export{e as default};`,
    );

    const report = await checkBuiltSite(dist, { base: '/goodb/' });
    const summary = report.broken.map(({ href, reason }) => `${href}: ${reason}`);

    assert.ok(summary.includes('/pt/: outside base /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('/goodb/../secret.txt: outside base /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('../secret.txt: outside base /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('/goodb/assets: no such page'), summary.join('\n'));
    assert.ok(summary.includes('/goodb/assets: no such asset'), summary.join('\n'));
    assert.ok(summary.includes('/assets/style.css: outside base /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('/goodb/assets/missing.js: no such asset'), summary.join('\n'));
    assert.ok(summary.includes('/index.html: search entry outside /goodb/'), summary.join('\n'));
    assert.ok(summary.includes('/goodb/missing.html: search entry: no such page'), summary.join('\n'));
    assert.ok(
      summary.includes('/goodb/index.html#no-such-anchor: search entry: no such anchor'),
      summary.join('\n'),
    );
    assert.ok(
      summary.includes('/goodb/pt/: locale "root" home page has no link to /goodb/pt/'),
      summary.join('\n'),
    );
    assert.ok(
      summary.includes('@localSearchIndexpt: missing local search index for locale "pt"'),
      summary.join('\n'),
    );
  } finally {
    rmSync(outer, { recursive: true, force: true });
  }
});

test('the search of the published part must not find a page of the next one', async () => {
  const dist = mkdtempSync(join(tmpdir(), 'dist-parts-'));
  try {
    for (const [folder, base] of [['', '/goodb/'], ['next/', '/goodb/next/']]) {
      mkdirSync(join(dist, folder, 'assets/chunks'), { recursive: true });
      writeFileSync(join(dist, folder, 'index.html'), '<h1>Home</h1>');

      // The published index also has an entry of the next part.
      const ids = folder === '' ? [`${base}index.html`, `${base}next/index.html`] : [`${base}index.html`];

      writeFileSync(
        join(dist, folder, 'assets/chunks/@localSearchIndexroot.a.js'),
        `export default ${JSON.stringify({ documentIds: { ...ids } })};`,
      );
    }

    const report = await checkBuiltSite(dist, { base: '/goodb/', next: 'next/', locales: ['root'] });

    assert.deepEqual(
      report.broken.map(({ href, reason }) => `${href}: ${reason}`),
      ['/goodb/next/index.html: search entry of /goodb/next/'],
    );
  } finally {
    rmSync(dist, { recursive: true, force: true });
  }
});
