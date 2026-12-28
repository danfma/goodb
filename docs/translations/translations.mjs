// Keeps the pages of `docs/pt/` together with their English pages.
//
// The manifest `pt/translations.json` records, for each translated page, the hash of the English page
// that it was translated from and the hash of the code blocks of that page. With the two, a code block
// that the translation changed (an error) is told apart from an English page that moved on (a warning:
// a change to a guide is never blocked by its translation).
//
// Whoever renames, splits or removes an English page corrects the paths in `pt/`, without translating.
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { join, posix } from 'node:path';
import { codeBlocks, linkTargets, LOCALE, readPage, translatedPages } from '../markdown/pages.mjs';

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
      errors.push({
        page: name,
        message:
          `has no English page ${page}: if it was renamed, move this page and its key in ${LOCALE}/${MANIFEST} ` +
          'to the new path; if it was removed, delete this page and run "npm run record"',
      });

      continue;
    }

    const translation = readPage(docs, name);
    const record = manifest[page];

    warnings.push(...linksToEnglish(translation, page, pages).map((message) => ({ page: name, message })));

    if (record === undefined) {
      errors.push({
        page: name,
        message:
          `is not in ${LOCALE}/${MANIFEST}: if the page was renamed, rename its key there; ` +
          `if the translation is new, run "npm run record -- ${page}"`,
      });

      continue;
    }

    const english = readPage(docs, page);
    const englishCode = codeBlocks(english);
    const translatedCode = codeBlocks(translation);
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
    errors.push({
      page: `${LOCALE}/${MANIFEST}`,
      message:
        `records ${page}, which has no translation: after a rename, rename the key to the new path; ` +
        'otherwise "npm run record" drops it',
    });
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

  writeManifest(docs, { ...readManifest(docs), [page]: { source: hash(english), code: hashBlocks(code) } });
}

/** Drops the records of pages that are gone, in English or in the translation, and returns their names. */
export function dropStaleRecords(docs) {
  const manifest = readManifest(docs);
  const stale = Object.keys(manifest).filter(
    (page) => !existsSync(join(docs, page)) || !existsSync(join(docs, LOCALE, page)),
  );

  if (stale.length > 0) {
    writeManifest(docs, Object.fromEntries(Object.entries(manifest).filter(([page]) => !stale.includes(page))));
  }

  return stale;
}

/** The links of a translation that lead to an English page although that page is translated. */
function linksToEnglish(translation, page, translated) {
  return linkTargets(translation)
    .filter((href) => !/^([a-z][a-z0-9+.-]*:|#)/i.test(href))
    .map((href) => decodeURIComponent(href.split('#')[0]))
    .map((path) => (path.startsWith('/') ? path.slice(1) : posix.join(LOCALE, posix.dirname(page), path)))
    .map((target) => `${target.replace(/\.(md|html)$/, '')}.md`)
    .filter((target) => translated.includes(target))
    .map((target) => `links to the English ${target}, which has a translation: link to ${LOCALE}/${target}`);
}

function writeManifest(docs, records) {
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
