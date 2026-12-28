// Keeps the pages of `docs/pt/` together with their English pages.
//
// The manifest `pt/translations.json` records, for each translated page, the hash of the English page
// that it was translated from and the hash of the code blocks of that page. With the two, a code block
// that the translation changed (an error) is told apart from an English page that moved on (a warning:
// a change to a guide is never blocked by its translation).
import { createHash } from 'node:crypto';
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

export const LOCALE = 'pt';
const MANIFEST = 'translations.json';

/**
 * The fenced code blocks of a page, also those inside lists and quotes: the info string and the
 * content, without the indentation of the opening fence. Indented code blocks are not read.
 */
export function codeBlocks(markdown) {
  const blocks = [];
  const lines = markdown.replaceAll('\r\n', '\n').split('\n');

  for (let index = 0; index < lines.length; index += 1) {
    const opening = /^([ \t>]*)(`{3,}|~{3,})\s*(.*)$/.exec(lines[index]);

    if (opening === null || (opening[2].startsWith('`') && opening[3].includes('`'))) {
      continue;
    }

    const [, indent, fence, info] = opening;
    const closing = new RegExp(`^[ \\t>]*${fence[0]}{${fence.length},}\\s*$`);
    const content = [];

    for (index += 1; index < lines.length && !closing.test(lines[index]); index += 1) {
      content.push(withoutIndent(lines[index], indent));
    }

    blocks.push({ info: info.trim(), content: content.join('\n') });
  }

  return blocks;
}

/** Compares every translated page with its English page and the manifest. */
export function checkTranslations(docs) {
  const errors = [];
  const warnings = [];
  const manifest = readManifest(docs);
  const pages = translatedPages(docs);

  for (const page of pages) {
    const name = `${LOCALE}/${page}`;

    if (!existsSync(join(docs, page))) {
      errors.push({ page: name, message: `has no English page ${page}` });
      continue;
    }

    const record = manifest[page];

    if (record === undefined) {
      errors.push({ page: name, message: `is not in ${LOCALE}/${MANIFEST}: run "npm run record -- ${page}"` });
      continue;
    }

    const english = read(docs, page);
    const englishCode = codeBlocks(english);
    const translatedCode = codeBlocks(read(docs, name));
    const outdated = record.source !== hash(english);
    const difference = firstDifference(englishCode, translatedCode);

    if (outdated) {
      warnings.push({ page: name, message: `is out of date: ${page} changed after it was translated` });
    }

    // Code that is still the recorded one differs only because the English page changed.
    if (difference !== null && !(outdated && record.code === hashBlocks(translatedCode))) {
      errors.push({ page: name, message: `${difference} (compared with ${page})` });
    }
  }

  for (const page of Object.keys(manifest).filter((recorded) => !pages.includes(recorded))) {
    errors.push({ page: `${LOCALE}/${MANIFEST}`, message: `records ${page}, which has no translation` });
  }

  return { errors, warnings, pages: pages.length };
}

/** Records that the translation of `page` is of the English page as it is now. */
export function recordTranslation(docs, page) {
  const english = read(docs, page);
  const code = codeBlocks(english);
  const difference = firstDifference(code, codeBlocks(read(docs, `${LOCALE}/${page}`)));

  if (difference !== null) {
    throw new Error(`${LOCALE}/${page}: ${difference}; nothing was recorded`);
  }

  const records = { ...readManifest(docs), [page]: { source: hash(english), code: hashBlocks(code) } };
  const sorted = Object.fromEntries(Object.entries(records).sort(([a], [b]) => a.localeCompare(b)));

  writeFileSync(join(docs, LOCALE, MANIFEST), `${JSON.stringify(sorted, null, 2)}\n`);
}

function translatedPages(docs) {
  return readdirSync(join(docs, LOCALE), { recursive: true })
    .filter((file) => file.endsWith('.md'))
    .map((file) => file.replaceAll('\\', '/'))
    .sort();
}

function readManifest(docs) {
  const path = join(docs, LOCALE, MANIFEST);

  return existsSync(path) ? JSON.parse(readFileSync(path, 'utf8')) : {};
}

function read(docs, page) {
  return readFileSync(join(docs, page), 'utf8').replaceAll('\r\n', '\n');
}

function hash(text) {
  return createHash('sha256').update(text).digest('hex');
}

function hashBlocks(blocks) {
  return hash(JSON.stringify(blocks));
}

function firstDifference(english, translated) {
  if (english.length !== translated.length) {
    return `has ${translated.length} code blocks and not ${english.length}`;
  }

  const index = english.findIndex(
    (block, at) => block.info !== translated[at].info || block.content !== translated[at].content,
  );

  return index === -1 ? null : `code block ${index + 1} differs`;
}

function withoutIndent(line, indent) {
  let at = 0;

  while (at < indent.length && line[at] === indent[at]) {
    at += 1;
  }

  return line.slice(at);
}
