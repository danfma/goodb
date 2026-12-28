// npm run check                      reports the translations that differ from their English pages
// npm run record -- [<page> ...]     drops the records of pages that are gone, then records that the
//                                    translation of each named page is up to date
import { fileURLToPath } from 'node:url';
import { checkTranslations, dropStaleRecords, recordTranslation } from './translations.mjs';

const docs = fileURLToPath(new URL('..', import.meta.url));
const [option, ...pages] = process.argv.slice(2);

if (option === '--record') {
  record(pages);
} else {
  report(checkTranslations(docs));
}

function record(pages) {
  const dropped = dropStaleRecords(docs);

  for (const page of dropped) {
    console.log(`dropped ${page}`);
  }

  if (dropped.length === 0 && pages.length === 0) {
    console.log('Nothing to drop. Name the pages to record, such as getting-started.md');
  }

  for (const page of pages) {
    recordTranslation(docs, page);
    console.log(`recorded ${page}`);
  }
}

function report({ errors, warnings, pages }) {
  const annotate = process.env.GITHUB_ACTIONS === 'true';

  for (const [level, findings] of [['warning', warnings], ['error', errors]]) {
    for (const { page, message } of findings) {
      console.log(annotate ? `::${level} file=docs/${page}::docs/${page} ${message}` : `${level}: docs/${page} ${message}`);
    }
  }

  console.log(`${pages} translated pages, ${errors.length} errors, ${warnings.length} warnings`);
  process.exitCode = errors.length === 0 ? 0 : 1;
}
