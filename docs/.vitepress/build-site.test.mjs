import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, realpathSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { buildSite, FRAME } from './build-site.mjs';
import { checkBuiltSite } from './built-links.mjs';
import { publishedHref, withPart } from './frame.mjs';
import { publishedSource } from './version.mjs';

const docs = fileURLToPath(new URL('..', import.meta.url));
const dependencies = join(docs, 'node_modules');
const repositoryUrl = 'https://github.com/danfma/goodb';

function git(cwd, ...args) {
  const identity = ['-c', 'user.name=Test', '-c', 'user.email=test@example.com', '-c', 'commit.gpgsign=false', '-c', 'tag.gpgsign=false'];

  return execFileSync('git', [...identity, ...args], { cwd, encoding: 'utf8' }).trim();
}

function write(root, file, content) {
  mkdirSync(dirname(join(root, file)), { recursive: true });
  writeFileSync(join(root, file), content);
}

function commit(root, message) {
  git(root, 'add', '.');
  git(root, 'commit', '-m', message);
}

// A configuration as a tag may have it: no base, no theme, and nothing about versions.
const TAG_CONFIG = `export default {
  title: 'Goodb',
  locales: {
    root: { label: 'English', lang: 'en-US', themeConfig: { sidebar: [{ text: 'Guide', link: '/guide' }] } },
    pt: { label: 'Português (Brasil)', lang: 'pt-BR' },
  },
  themeConfig: { i18nRouting: false, search: { provider: 'local' } },
};
`;

function repositoryWithRelease() {
  const root = realpathSync(mkdtempSync(join(tmpdir(), 'goodb-site-')));
  git(root, 'init', '-b', 'main');

  write(root, '.gitignore', 'node_modules\ndist\ncache\n');
  write(root, 'docs/.vitepress/config.mjs', TAG_CONFIG);
  write(root, 'docs/index.md', '# Goodb\n\nPublished words.\n');
  write(root, 'docs/guide.md', '# Guide\n\nOldsyntax.\n');
  write(root, 'docs/pt/index.md', '# Goodb\n\nPalavras publicadas.\n');
  // The tag's own links to a file outside the pages, which its configuration writes on `main`.
  write(root, 'docs/outside.md', `# Outside\n\n[Language](${repositoryUrl}/blob/main/llms.txt)\n`);
  commit(root, 'release');
  git(root, 'tag', 'v0.1.0-alpha.1');

  return root;
}

test('the root is built from the newest tag, or from its docs branch on the remote', () => {
  const root = repositoryWithRelease();

  try {
    assert.equal(publishedSource(root).ref, 'refs/tags/v0.1.0-alpha.1');

    git(root, 'update-ref', 'refs/remotes/origin/docs-v0.0.9', 'HEAD');
    assert.equal(publishedSource(root).ref, 'refs/tags/v0.1.0-alpha.1');

    git(root, 'update-ref', 'refs/remotes/origin/docs-v0.1.0-alpha.1', 'HEAD');

    assert.equal(publishedSource(root).ref, 'refs/remotes/origin/docs-v0.1.0-alpha.1');
    assert.equal(publishedSource(root).name, 'docs-v0.1.0-alpha.1');
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('the published pages of a docs branch are edited there, and those of a tag on main', () => {
  const editLink = { pattern: `${repositoryUrl}/edit/main/docs/:path` };
  const patternOf = (ref) =>
    withPart({ locales: { root: { themeConfig: { editLink } } } }, { current: 'published', ref }).locales.root.themeConfig.editLink
      .pattern;

  assert.equal(patternOf('v0.1.0-alpha.1'), editLink.pattern);
  assert.equal(patternOf('docs-v0.1.0-alpha.1'), `${repositoryUrl}/edit/docs-v0.1.0-alpha.1/docs/:path`);
});

test('a build that is no part of the site has the mark, at its own base', () => {
  const config = withPart({ base: '/goodb/' }, null);

  assert.deepEqual(config.head, [['link', { rel: 'icon', type: 'image/svg+xml', href: '/goodb/brand/logo-small.svg' }]]);
  assert.equal(config.themeConfig.logo.dark, '/brand/logo-dark.svg');
});

test('withPart appends VersionSwitch to locale navs and rewrites multi-sidebars and top-level themeConfig to the published ref', () => {
  const framed = withPart(
    {
      themeConfig: {
        nav: [{ text: 'Repo', link: `${repositoryUrl}/blob/main/README.md` }],
        sidebar: {
          '/contributing/': {
            base: '/contributing/',
            items: [{ text: 'AGENTS', link: `${repositoryUrl}/blob/main/AGENTS.md` }],
          },
        },
      },
      locales: {
        root: {
          themeConfig: {
            nav: [{ text: 'Use Goodb', link: '/getting-started' }],
            sidebar: {
              '/': [{ text: 'Ref', items: [{ text: 'llms', link: `${repositoryUrl}/blob/main/llms.txt` }] }],
              '/contributing/': {
                base: '/contributing/',
                items: [{ text: 'Repo', items: [{ text: 'notes', link: `${repositoryUrl}/tree/main/contributing` }] }],
              },
            },
          },
        },
        pt: {
          themeConfig: {
            nav: [{ text: 'Usar o Goodb', link: '/pt/getting-started' }],
          },
        },
      },
    },
    { current: 'published', ref: 'v0.1.0-alpha.2', base: '/goodb/', publishedBase: '/goodb/', nextBase: '/goodb/next/', version: '0.1.0-alpha.2', tag: 'v0.1.0-alpha.2' },
  );

  assert.equal(framed.themeConfig.nav[0].link, `${repositoryUrl}/blob/v0.1.0-alpha.2/README.md`);
  assert.deepEqual(framed.themeConfig.nav.at(-1), { component: 'VersionSwitch' });
  assert.equal(framed.themeConfig.sidebar['/contributing/'].base, '/contributing/');
  assert.equal(
    framed.themeConfig.sidebar['/contributing/'].items[0].link,
    `${repositoryUrl}/blob/v0.1.0-alpha.2/AGENTS.md`,
  );
  assert.deepEqual(framed.locales.root.themeConfig.nav.at(-1), { component: 'VersionSwitch' });
  assert.deepEqual(framed.locales.pt.themeConfig.nav.at(-1), { component: 'VersionSwitch' });
  assert.equal(
    framed.locales.root.themeConfig.sidebar['/'][0].items[0].link,
    `${repositoryUrl}/blob/v0.1.0-alpha.2/llms.txt`,
  );
  assert.equal(framed.locales.root.themeConfig.sidebar['/contributing/'].base, '/contributing/');
  assert.equal(
    framed.locales.root.themeConfig.sidebar['/contributing/'].items[0].items[0].link,
    `${repositoryUrl}/tree/v0.1.0-alpha.2/contributing`,
  );
});

test('a page of next leads to the same page of the published version, or to its home page', () => {
  const published = { publishedBase: '/goodb/', publishedPages: ['index.html', 'guides/a.html', 'pt/index.html'] };

  assert.equal(publishedHref('guides/a.md', published), '/goodb/guides/a.html');
  assert.equal(publishedHref('guides/new.md', published), '/goodb/');
  assert.equal(publishedHref('pt/new.md', published), '/goodb/pt/');
  assert.equal(publishedHref('index.md', published), '/goodb/');
});

test('the tools of the tag build its pages, with the base, the switch and the notice of this tree', async () => {
  const root = repositoryWithRelease();

  try {
    // What `main` has after the tag: new pages, and a configuration that applies the frame itself, which the
    // root must not apply twice once a tag has it too.
    for (const name of FRAME) {
      cpSync(join(docs, name), join(root, 'docs', name), { recursive: true });
    }

    const config = TAG_CONFIG.replace('export default {', 'const config = {');

    write(
      root,
      'docs/.vitepress/config.mjs',
      `import { partFromEnvironment, withPart } from './frame.mjs';\n${config}\nexport default withPart(config, partFromEnvironment());\n`,
    );
    write(root, 'docs/index.md', '# Goodb\n\nUnreleased words.\n');
    write(root, 'docs/added.md', '# Added\n\nNewsyntax.\n');
    commit(root, 'next');
    symlinkSync(dependencies, join(root, 'docs/node_modules'), 'junction');

    buildSite(root, { install: (docs) => symlinkSync(dependencies, join(docs, 'node_modules'), 'junction') });

    const dist = join(root, 'docs/.vitepress/dist');
    const read = (file) => readFileSync(join(dist, file), 'utf8');
    const search = (folder, locale) => {
      const chunks = join(dist, folder, 'assets/chunks');

      return readFileSync(join(chunks, readdirSync(chunks).find((file) => file.startsWith(`@localSearchIndex${locale}.`))), 'utf8');
    };

    assert.match(read('index.html'), /Published words/);
    assert.match(read('next/index.html'), /Unreleased words/);
    assert.ok(!existsSync(join(dist, 'added.html')));
    assert.ok(existsSync(join(dist, 'next/added.html')));

    assert.match(read('index.html'), /href="\/goodb\/assets\//);
    assert.match(read('next/index.html'), /href="\/goodb\/next\/assets\//);

    for (const [page, current, other] of [
      ['index.html', '/goodb/', '/goodb/next/'],
      ['next/index.html', '/goodb/next/', '/goodb/'],
      ['pt/index.html', '/goodb/pt/', '/goodb/next/pt/'],
      ['next/pt/index.html', '/goodb/next/pt/', '/goodb/pt/'],
    ]) {
      const switcher = read(page).match(/<nav class="version-switch"[^>]*>.*?<\/nav>/s)[0];

      assert.match(switcher, new RegExp(`href="${current}" aria-current="true"`));
      assert.match(switcher, new RegExp(`href="${other}"(?! aria-current)`));
    }

    // The tag has no file of the mark: both parts take them, and the addresses of their own base, from this tree.
    for (const [folder, base] of [
      ['', '/goodb/'],
      ['next/', '/goodb/next/'],
    ]) {
      for (const home of ['index.html', 'pt/index.html']) {
        const html = read(`${folder}${home}`);

        assert.match(html, new RegExp(`<link rel="icon" type="image/svg\\+xml" href="${base}brand/logo-small.svg">`));

        for (const file of ['logo.svg', 'logo-dark.svg', 'wordmark.svg', 'wordmark-dark.svg']) {
          assert.match(html, new RegExp(`<img[^>]* src="${base}brand/${file}"`), `${folder}${home} shows ${file}`);
        }
      }

      assert.ok(existsSync(join(dist, folder, 'brand/logo-small.svg')));
      assert.ok(!existsSync(join(dist, folder, 'public')), 'the note of the mark is not a page');
    }

    // The wordmark is on the home pages alone.
    assert.doesNotMatch(read('guide.html'), /brand\/wordmark/);
    assert.doesNotMatch(read('next/guide.html'), /brand\/wordmark/);

    assert.doesNotMatch(read('index.html'), /version-notice/);
    assert.doesNotMatch(read('guide.html'), /version-notice/);
    assert.match(read('next/guide.html'), /<a href="\/goodb\/guide\.html" target="_self"/);
    assert.match(read('next/added.html'), /<a href="\/goodb\/" target="_self"/);

    assert.match(read('outside.html'), new RegExp(`href="${repositoryUrl}/blob/v0.1.0-alpha.1/llms.txt"`));
    assert.match(read('next/outside.html'), new RegExp(`href="${repositoryUrl}/blob/main/llms.txt"`));

    assert.doesNotMatch(search('', 'root'), /\/goodb\/next\/|newsyntax/i);
    assert.match(search('next', 'root'), /\/goodb\/next\/added\.html/);
    assert.doesNotMatch(search('next', 'root'), /"\/goodb\/(?!next\/)/);

    const report = await checkBuiltSite(dist, { base: '/goodb/', next: 'next/' });
    assert.deepEqual(report.broken, []);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
