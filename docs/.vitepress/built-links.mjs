// VitePress fails on a link to a page that does not exist, and does not look at the `#fragment` of a
// link. This reads the built site and looks for both, in the content and in the menus.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, posix } from 'node:path';

/** The links of the built pages under `dist` that lead to no page, or to no element of their page. */
export function brokenLinks(dist) {
  const files = readdirSync(dist, { recursive: true }).map((file) => file.replaceAll('\\', '/'));

  const pages = new Map(
    files.filter((file) => file.endsWith('.html')).map((file) => [file, readFileSync(join(dist, file), 'utf8')]),
  );

  const anchors = new Map(
    [...pages].map(([page, html]) => [page, new Set(attributes(html, /\sid="([^"]*)"/g))]),
  );

  const broken = [];
  let count = 0;

  for (const [page, html] of pages) {
    for (const href of attributes(html, /<a\s[^>]*?href="([^"]*)"/g)) {
      if (/^([a-z][a-z0-9+.-]*:|\/\/)/i.test(href)) {
        continue;
      }

      count += 1;

      const [path, fragment] = href.split('#');
      const target = targetOf(page, decodeURIComponent(path));

      if (!pages.has(target) && !existsSync(join(dist, target))) {
        broken.push({ page, href, reason: 'no such page' });
      } else if (fragment && anchors.has(target) && !anchors.get(target).has(decodeURIComponent(fragment))) {
        broken.push({ page, href, reason: 'no such anchor' });
      }
    }
  }

  return { broken, count, pages: pages.size };
}

/** The file under `dist` that a link of `page` leads to. */
function targetOf(page, path) {
  if (path === '') {
    return page;
  }

  const target = posix.join(path.startsWith('/') ? '.' : posix.dirname(page), path);

  return target === '.' || path.endsWith('/') ? posix.join(target, 'index.html') : target;
}

function attributes(html, pattern) {
  return [...html.matchAll(pattern)].map((match) => match[1].replaceAll('&quot;', '"').replaceAll('&amp;', '&'));
}
