// What the pages of docs/ are and what is in them, for the menu of the site and for the check of the
// translations. The Markdown is read by markdown-it, the parser that VitePress is built on.
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import MarkdownIt from 'markdown-it';

export const LOCALE = 'pt';

const parser = new MarkdownIt({ html: true });

/** The English pages, as paths under `docs/`. */
export function englishPages(docs) {
  return markdownFiles(
    docs,
    (folder, path) =>
      folder !== LOCALE &&
      folder !== 'node_modules' &&
      !folder.startsWith('.') &&
      path !== 'diagnostics/examples' &&
      path !== 'benchmarks/results' &&
      // Files that the site copies as they are, and shared benchmark report scripts.
      path !== 'public' &&
      path !== 'benchmark-reports',
  ).filter((file) => !/\[[^\]]+\]\.md$/.test(file));
}

/** The pages that have a translation, as paths under `docs/pt/`. */
export function translatedPages(docs) {
  return markdownFiles(join(docs, LOCALE), () => true);
}

/** The code blocks of a page: the info string and the content, as the site shows them. */
export function codeBlocks(markdown) {
  return parser
    .parse(markdown, {})
    .filter((token) => token.type === 'fence' || token.type === 'code_block')
    .map((token) => ({ info: token.info.trim(), content: token.content }));
}

/** The text of the first level 1 heading of a page, or `undefined`. */
export function pageTitle(markdown) {
  const tokens = parser.parse(markdown, {});
  const at = tokens.findIndex((token) => token.type === 'heading_open' && token.tag === 'h1');

  return at === -1
    ? undefined
    : tokens[at + 1].children
        .filter((token) => token.type === 'text' || token.type === 'code_inline')
        .map((token) => token.content)
        .join('');
}

/** The addresses that a page links to, percent-encoded. */
export function linkTargets(markdown) {
  return parser
    .parse(markdown, {})
    .flatMap((token) => token.children ?? [])
    .filter((token) => token.type === 'link_open')
    .map((token) => token.attrGet('href'));
}

export function readPage(docs, page) {
  return readFileSync(join(docs, page), 'utf8').replaceAll('\r\n', '\n');
}

/** The anchor that GitHub gives a heading, so `#fragment` links mean the same in both places. */
export function githubAnchor(heading) {
  return heading
    .toLowerCase()
    .replace(/[^\p{L}\p{M}\p{N}\p{Pc} -]/gu, '')
    .replaceAll(' ', '-');
}

function markdownFiles(root, entersFolder, folder = '') {
  return readdirSync(join(root, folder), { withFileTypes: true })
    .flatMap((entry) => {
      const path = folder === '' ? entry.name : `${folder}/${entry.name}`;

      if (entry.isDirectory()) {
        return entersFolder(entry.name, path) ? markdownFiles(root, entersFolder, path) : [];
      }

      return entry.name.endsWith('.md') ? [path] : [];
    })
    .sort();
}
