// Builds the two parts of the site into `dist`: the last published version at the root, from its tag, and
// the working tree under `next/`.
//
// The pages of the tag are built with the tools of the tag, which know its pages: its sidebar, its grammars,
// and the C# sources of its diagnostics. Only what makes the two parts one site, which a tag may not have,
// is put over them: `frame.mjs` and the theme, from this folder, and the files of the mark, from `public/brand`.
import { execFileSync } from 'node:child_process';
import { cpSync, mkdtempSync, readdirSync, realpathSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { BASE, NEXT } from './site.mjs';
import { publishedSource } from './version.mjs';

const WRAPPER = `// Written by build-site.mjs.
import config from './tag-config.mjs';
import { partFromEnvironment, withPart } from './frame.mjs';

export default withPart(config, partFromEnvironment());
`;

// Relative to `docs/`.
export const FRAME = ['.vitepress/frame.mjs', '.vitepress/version-notice.mjs', '.vitepress/theme', 'public/brand'];

/** Puts the files of `ref` in `directory`, without touching the working tree or the git data. */
export function extractRef(repositoryRoot, ref, directory) {
  const archive = join(directory, '.archive.tar');

  execFileSync('git', ['archive', '--format=tar', `--output=${archive}`, ref], { cwd: repositoryRoot });
  execFileSync('tar', ['-xf', archive, '-C', directory]);
  rmSync(archive);
}

/** Puts the frame of `source`, a `docs/` folder, over the `docs/` folder of the tag. */
export function putFrame(source, docs) {
  const vitepress = join(docs, '.vitepress');

  renameSync(join(vitepress, 'config.mjs'), join(vitepress, 'tag-config.mjs'));
  writeFileSync(join(vitepress, 'config.mjs'), WRAPPER);

  for (const name of FRAME) {
    rmSync(join(docs, name), { recursive: true, force: true });
    cpSync(join(source, name), join(docs, name), { recursive: true });
  }
}

function installDependencies(docs) {
  execFileSync('npm', ['ci', '--no-audit', '--no-fund'], { cwd: docs, stdio: 'inherit' });
}

function vitepressBuild(docs, part, args = []) {
  execFileSync(process.execPath, [join(docs, 'node_modules/vitepress/bin/vitepress.js'), 'build', '.', ...args], {
    cwd: docs,
    stdio: 'inherit',
    env: { ...process.env, GOODB_DOCS_PART: JSON.stringify(part) },
  });
}

export function buildSite(repositoryRoot, { install = installDependencies } = {}) {
  const source = publishedSource(repositoryRoot);
  const docs = join(repositoryRoot, 'docs');
  const dist = join(docs, '.vitepress/dist');
  const common = { publishedBase: BASE, nextBase: `${BASE}${NEXT}`, version: source.version, tag: source.tag };
  const stage = realpathSync(mkdtempSync(join(tmpdir(), 'goodb-docs-')));

  console.log(`The root is built from ${source.ref}.`);
  rmSync(dist, { recursive: true, force: true });

  try {
    extractRef(repositoryRoot, source.ref, stage);
    install(join(stage, 'docs'));
    putFrame(docs, join(stage, 'docs'));
    vitepressBuild(join(stage, 'docs'), { ...common, current: 'published', base: BASE, ref: source.name });
    cpSync(join(stage, 'docs/.vitepress/dist'), dist, { recursive: true });
  } finally {
    rmSync(stage, { recursive: true, force: true });
  }

  const publishedPages = readdirSync(dist, { recursive: true })
    .map((file) => file.replaceAll('\\', '/'))
    .filter((file) => file.endsWith('.html'));

  vitepressBuild(
    docs,
    { ...common, current: 'next', base: common.nextBase, publishedPages },
    ['--outDir', join(dist, NEXT)],
  );
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  buildSite(fileURLToPath(new URL('../..', import.meta.url)));
}
