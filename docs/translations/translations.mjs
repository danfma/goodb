// Keeps the pages of `docs/pt/` together with their English pages.
//
// The manifest `pt/translations.json` records, for each translated page, the hash of the English page
// that it was translated from and the hash of the code blocks of that page. With the two, a code block
// that the translation changed (an error) is told apart from an English page that moved on (a warning:
// a change to a guide is never blocked by its translation).
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { codeBlocks, LOCALE, readPage, translatedPages } from '../markdown/pages.mjs';

const MANIFEST = 'translations.json';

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

    const english = readPage(docs, page);
    const englishCode = codeBlocks(english);
    const translatedCode = codeBlocks(readPage(docs, name));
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
  const english = readPage(docs, page);
  const code = codeBlocks(english);
  const difference = firstDifference(code, codeBlocks(readPage(docs, `${LOCALE}/${page}`)));

  if (difference !== null) {
    throw new Error(`${LOCALE}/${page}: ${difference}; nothing was recorded`);
  }

  const records = { ...readManifest(docs), [page]: { source: hash(english), code: hashBlocks(code) } };
  const sorted = Object.fromEntries(Object.entries(records).sort(([a], [b]) => a.localeCompare(b)));

  writeFileSync(join(docs, LOCALE, MANIFEST), `${JSON.stringify(sorted, null, 2)}\n`);
}

function readManifest(docs) {
  const path = join(docs, LOCALE, MANIFEST);

  return existsSync(path) ? JSON.parse(readFileSync(path, 'utf8')) : {};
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
