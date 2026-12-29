import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { build } from 'vitepress';
import { compareVersions, latestPublishedTag, parseVersion, readVersionNotice } from './version.mjs';
import { noticeForPage } from './version-notice.mjs';

const docsDir = fileURLToPath(new URL('..', import.meta.url));
const themeDir = fileURLToPath(new URL('./theme', import.meta.url));
const repositoryUrl = 'https://github.com/danfma/goodb';

function git(cwd, args) {
  return execFileSync('git', args, {
    cwd,
    encoding: 'utf8',
    env: {
      ...process.env,
      GIT_AUTHOR_NAME: 'Test',
      GIT_AUTHOR_EMAIL: 'test@example.com',
      GIT_COMMITTER_NAME: 'Test',
      GIT_COMMITTER_EMAIL: 'test@example.com',
    },
  }).trim();
}

function initRepo(dir) {
  git(dir, ['init', '-b', 'main']);
  git(dir, ['config', 'commit.gpgsign', 'false']);
  git(dir, ['config', 'tag.gpgsign', 'false']);
}

function commitFile(dir, file, content, message) {
  writeFileSync(join(dir, file), content);
  git(dir, ['add', file]);
  git(dir, ['commit', '-m', message]);
}

test('orders v* tags by SemVer precedence, not lexicographically', () => {
  const tags = [
    'v0.1.0-alpha.10',
    'v0.1.0-alpha.2',
    'v0.1.0-alpha.1',
    'v0.1.0-beta.1',
    'v0.1.0-rc.1',
    'v0.1.0',
    'v0.2.0-alpha.1',
    'v0.10.0-alpha.1',
    'v1.0.0-1',
    'v1.0.0-alpha',
    'v1.0.0-alpha.1',
    'v1.0.0',
  ];

  const sorted = [...tags].sort(compareVersions);

  assert.deepEqual(sorted, [
    'v0.1.0-alpha.1',
    'v0.1.0-alpha.2',
    'v0.1.0-alpha.10',
    'v0.1.0-beta.1',
    'v0.1.0-rc.1',
    'v0.1.0',
    'v0.2.0-alpha.1',
    'v0.10.0-alpha.1',
    'v1.0.0-1',
    'v1.0.0-alpha',
    'v1.0.0-alpha.1',
    'v1.0.0',
  ]);
});

test('picks the newest valid v* tag and ignores non-semver tags', () => {
  assert.deepEqual(
    latestPublishedTag(['composite-tip', 'v-wip', 'v0.1.0-alpha.2', 'v0.1.0-alpha.10', 'v0.1.0-alpha.9']),
    { tag: 'v0.1.0-alpha.10', version: '0.1.0-alpha.10' },
  );

  assert.equal(latestPublishedTag(['composite-tip', 'v-not-a-version', '0.1.0']), null);
  assert.equal(latestPublishedTag([]), null);
  assert.equal(parseVersion('v01.0.0'), null);
  assert.equal(parseVersion('v0.1.0-alpha.01'), null);
  assert.equal(compareVersions('v1.0.0+build.1', 'v1.0.0+build.2'), 0);
});

test('without any tag, shows the next-version notice by default and fails when a tag is required', () => {
  const repo = mkdtempSync(join(tmpdir(), 'goodb-version-notag-'));
  try {
    initRepo(repo);
    commitFile(repo, 'a.txt', '1', 'chore: initial');

    assert.deepEqual(readVersionNotice(repo), { show: true, tag: null, version: null });
    assert.throws(() => readVersionNotice(repo, { requireTag: true }), /No v\* release tag/);
  } finally {
    rmSync(repo, { recursive: true, force: true });
  }
});

test('hides the notice when HEAD is the commit of the newest tag, and shows it after new commits', () => {
  const repo = mkdtempSync(join(tmpdir(), 'goodb-version-tag-'));
  try {
    initRepo(repo);
    commitFile(repo, 'a.txt', '1', 'chore: first');
    git(repo, ['tag', 'v0.1.0-alpha.2']);

    assert.deepEqual(readVersionNotice(repo), {
      show: false,
      tag: 'v0.1.0-alpha.2',
      version: '0.1.0-alpha.2',
    });

    commitFile(repo, 'a.txt', '2', 'chore: second');

    assert.deepEqual(readVersionNotice(repo), {
      show: true,
      tag: 'v0.1.0-alpha.2',
      version: '0.1.0-alpha.2',
    });

    // Annotated tag on HEAD also hides the notice, and alpha.10 beats alpha.2.
    git(repo, ['tag', '-a', 'v0.1.0-alpha.10', '-m', 'release']);

    assert.deepEqual(readVersionNotice(repo), {
      show: false,
      tag: 'v0.1.0-alpha.10',
      version: '0.1.0-alpha.10',
    });
  } finally {
    rmSync(repo, { recursive: true, force: true });
  }
});

test('formats notice text for English, Portuguese, diagnostics, and missing tags', () => {
  const withTag = { show: true, tag: 'v0.1.0-alpha.1', version: '0.1.0-alpha.1', repositoryUrl };
  const withoutTag = { show: true, tag: null, version: null, repositoryUrl };
  const hidden = { show: false, tag: 'v0.1.0-alpha.1', version: '0.1.0-alpha.1', repositoryUrl };

  assert.equal(noticeForPage(hidden, { locale: 'root', relativePath: 'index.md' }), null);

  const en = noticeForPage(withTag, { locale: 'root', relativePath: 'guides/goodbql-schema.md' });
  assert.equal(en.label, 'Version notice');
  assert.equal(en.version, '0.1.0-alpha.1');
  assert.equal(en.href, 'https://github.com/danfma/goodb/tree/v0.1.0-alpha.1/docs');
  assert.equal(en.diagnosticNote, null);

  const pt = noticeForPage(withTag, { locale: 'pt', relativePath: 'pt/getting-started.md' });
  assert.equal(pt.label, 'Aviso de versão');
  assert.equal(pt.version, '0.1.0-alpha.1');
  assert.equal(pt.href, 'https://github.com/danfma/goodb/tree/v0.1.0-alpha.1/docs');
  assert.equal(pt.diagnosticNote, null);

  const diag = noticeForPage(withTag, { locale: 'root', relativePath: 'diagnostics/ORM001.md' });
  assert.match(diag.diagnosticNote, /diagnostic/i);

  const diagIndex = noticeForPage(withTag, { locale: 'root', relativePath: 'diagnostics/index.md' });
  assert.match(diagIndex.diagnosticNote, /diagnostics/i);

  const diagPt = noticeForPage(withTag, { locale: 'pt', relativePath: 'pt/diagnostics/ORM001.md' });
  assert.match(diagPt.diagnosticNote, /diagnóstico/i);

  const diagIndexPt = noticeForPage(withTag, { locale: 'pt', relativePath: 'pt/diagnostics/index.md' });
  assert.match(diagIndexPt.diagnosticNote, /diagnósticos/i);

  const noTagEn = noticeForPage(withoutTag, { locale: 'root', relativePath: 'index.md' });
  assert.equal(noTagEn.version, null);
  assert.equal(noTagEn.href, null);

  const withBuildMeta = { show: true, tag: 'v0.1.0+build.1', version: '0.1.0+build.1', repositoryUrl };
  assert.equal(
    noticeForPage(withBuildMeta, { locale: 'root', relativePath: 'index.md' }).href,
    'https://github.com/danfma/goodb/tree/v0.1.0%2Bbuild.1/docs',
  );

  const noTagPt = noticeForPage(withoutTag, { locale: 'pt', relativePath: 'pt/index.md' });
  assert.equal(noTagPt.version, null);
  assert.equal(noTagPt.href, null);
});

async function buildSampleSite(versionNotice) {
  const siteDir = realpathSync(mkdtempSync(join(tmpdir(), 'goodb-vp-notice-')));

  try {
    const vitepressDir = join(siteDir, '.vitepress');
    const siteThemeDir = join(vitepressDir, 'theme');
    const themeEntry = pathToFileURL(join(themeDir, 'index.js')).href;

    mkdirSync(siteThemeDir, { recursive: true });
    mkdirSync(join(siteDir, 'pt'), { recursive: true });
    mkdirSync(join(siteDir, 'diagnostics'), { recursive: true });
    symlinkSync(join(docsDir, 'node_modules'), join(siteDir, 'node_modules'), 'junction');

    writeFileSync(join(siteThemeDir, 'index.js'), `export { default } from ${JSON.stringify(themeEntry)};\n`);
    writeFileSync(
      join(vitepressDir, 'config.mjs'),
      `export default {
      title: 'Goodb',
      locales: {
        root: { label: 'English', lang: 'en-US' },
        pt: { label: 'Português (Brasil)', lang: 'pt-BR' },
      },
      themeConfig: {
        versionNotice: ${JSON.stringify(versionNotice)},
      },
    };\n`,
    );

    writeFileSync(join(siteDir, 'index.md'), '# Goodb Documentation\n\nHello.\n');
    writeFileSync(join(siteDir, 'pt', 'index.md'), '# Documentação do Goodb\n\nOlá.\n');
    writeFileSync(join(siteDir, 'diagnostics', 'index.md'), '# Diagnostics\n\nAll diagnostics.\n');
    writeFileSync(join(siteDir, 'diagnostics', 'ORM001.md'), '# ORM001: Syntax error\n\nDetails.\n');

    await build(siteDir, { logLevel: 'silent' });

    return {
      siteDir,
      read: (relative) => readFileSync(join(vitepressDir, 'dist', relative), 'utf8'),
      cleanup: () => rmSync(siteDir, { recursive: true, force: true }),
    };
  } catch (error) {
    rmSync(siteDir, { recursive: true, force: true });
    throw error;
  }
}

test('built pages render the notice above the title in English, Portuguese, and diagnostics', async () => {
  const site = await buildSampleSite({
    show: true,
    tag: 'v0.1.0-alpha.1',
    version: '0.1.0-alpha.1',
    repositoryUrl,
  });

  try {
    const enHtml = site.read('index.html');
    const enNoticePos = enHtml.indexOf('aria-label="Version notice"');
    const enTitlePos = enHtml.indexOf('<h1 ');
    assert.ok(enNoticePos !== -1 && enNoticePos < enTitlePos, 'English notice should appear before <h1>');
    assert.match(enHtml, /This is the documentation of the next version\./);
    assert.match(enHtml, /The last one published is <strong[^>]*>0\.1\.0-alpha\.1<\/strong>/);
    assert.match(
      enHtml,
      /<a href="https:\/\/github\.com\/danfma\/goodb\/tree\/v0\.1\.0-alpha\.1\/docs"[^>]*>read its documentation<\/a>/,
    );
    assert.doesNotMatch(enHtml, /This diagnostic may be different/);

    const ptHtml = site.read('pt/index.html');
    const ptNoticePos = ptHtml.indexOf('aria-label="Aviso de versão"');
    const ptTitlePos = ptHtml.indexOf('<h1 ');
    assert.ok(ptNoticePos !== -1 && ptNoticePos < ptTitlePos, 'Portuguese notice should appear before <h1>');
    assert.match(ptHtml, /Esta é a documentação da próxima versão\./);
    assert.match(ptHtml, /A última versão publicada é <strong[^>]*>0\.1\.0-alpha\.1<\/strong>/);
    assert.match(
      ptHtml,
      /<a href="https:\/\/github\.com\/danfma\/goodb\/tree\/v0\.1\.0-alpha\.1\/docs"[^>]*>leia a documentação dessa versão<\/a>/,
    );

    const diagIndexHtml = site.read('diagnostics/index.html');
    assert.match(diagIndexHtml, /Diagnostics may be different in the published version\./);

    const diagHtml = site.read('diagnostics/ORM001.html');
    const diagNoticePos = diagHtml.indexOf('aria-label="Version notice"');
    const diagTitlePos = diagHtml.indexOf('<h1 ');
    assert.ok(diagNoticePos !== -1 && diagNoticePos < diagTitlePos, 'Diagnostic notice should appear before <h1>');
    assert.match(diagHtml, /This diagnostic may be different in the published version\./);
  } finally {
    site.cleanup();
  }
});

test('built pages handle missing tag and release-commit builds', async () => {
  const noTagSite = await buildSampleSite({ show: true, tag: null, version: null, repositoryUrl });
  try {
    const enHtml = noTagSite.read('index.html');
    assert.match(enHtml, /This is the documentation of the next version\./);
    assert.doesNotMatch(enHtml, /The last one published/);

    const ptHtml = noTagSite.read('pt/index.html');
    assert.match(ptHtml, /Esta é a documentação da próxima versão\./);
    assert.doesNotMatch(ptHtml, /A última versão publicada/);
  } finally {
    noTagSite.cleanup();
  }

  const releaseSite = await buildSampleSite({
    show: false,
    tag: 'v0.1.0-alpha.1',
    version: '0.1.0-alpha.1',
    repositoryUrl,
  });
  try {
    assert.doesNotMatch(releaseSite.read('index.html'), /version-notice/);
    assert.doesNotMatch(releaseSite.read('pt/index.html'), /version-notice/);
    assert.doesNotMatch(releaseSite.read('diagnostics/ORM001.html'), /version-notice/);
  } finally {
    releaseSite.cleanup();
  }
});
