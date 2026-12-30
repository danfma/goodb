// Run by `npm run build`, after `build-site.mjs`.
import { fileURLToPath } from 'node:url';
import { checkBuiltSite } from './built-links.mjs';
import { BASE, LOCALES, NEXT } from './site.mjs';

const { broken, count, assets, pages, searchDocs } = await checkBuiltSite(
  fileURLToPath(new URL('dist', import.meta.url)),
  { base: BASE, next: NEXT, locales: LOCALES },
);

for (const { page, href, reason } of broken) {
  console.error(`error: ${page} -> ${href}: ${reason}`);
}

console.log(
  `${pages} pages, ${count} internal links, ${assets} asset refs, ${searchDocs} search entries, ${broken.length} broken`,
);

process.exitCode = broken.length === 0 && pages > 0 ? 0 : 1;
