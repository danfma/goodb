// Run by `npm run build`, after VitePress.
import { fileURLToPath } from 'node:url';
import { checkBuiltSite } from './built-links.mjs';
import { BASE, LOCALES } from './site.mjs';

const { broken, count, assets, pages, searchDocs } = await checkBuiltSite(
  fileURLToPath(new URL('dist', import.meta.url)),
  { base: BASE, locales: LOCALES },
);

for (const { page, href, reason } of broken) {
  console.error(`error: ${page} -> ${href}: ${reason}`);
}

console.log(
  `${pages} pages, ${count} internal links, ${assets} asset refs, ${searchDocs} search entries, ${broken.length} broken`,
);

process.exitCode = broken.length === 0 && pages > 0 ? 0 : 1;
