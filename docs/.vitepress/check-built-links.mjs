// Run by `npm run build`, after VitePress.
import { fileURLToPath } from 'node:url';
import { brokenLinks } from './built-links.mjs';

const { broken, count, pages } = brokenLinks(fileURLToPath(new URL('dist', import.meta.url)));

for (const { page, href, reason } of broken) {
  console.error(`error: ${page} links to ${href}: ${reason}`);
}

console.log(`${pages} pages, ${count} internal links, ${broken.length} broken`);
process.exitCode = broken.length === 0 && pages > 0 ? 0 : 1;
