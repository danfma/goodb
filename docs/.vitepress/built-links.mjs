// VitePress fails on a link to a page that does not exist, and does not check `#fragment` anchors,
// asset paths under `base`, language links, or local search index entries. This reads the built
// site under `dist` and verifies all of them.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, posix } from 'node:path';
import { pathToFileURL } from 'node:url';

const EXTERNAL = /^([a-z][a-z0-9+.-]*:|\/\/)/i;

/**
 * Checks all internal `<a href>` links and local assets (`<link href>`, `<script src>`, `<img src>`)
 * of the built pages under `dist`, enforcing that root-relative URLs stay under `base`.
 */
export function brokenLinks(dist, { base = '/' } = {}) {
  const normalizedBase = normalizeBase(base);
  const built = readBuiltPages(dist);

  return checkLinksAndAssets(dist, built, normalizedBase);
}

/**
 * Verifies the entire built site under `base`: links, anchors, assets, every locale home page and
 * cross-locale links, and the local search index chunks for each locale.
 *
 * With `next`, the folder of a second part of the site, the links and assets of both are checked together,
 * since each part links to the other, and the home pages and search indexes of each on their own.
 */
export async function checkBuiltSite(dist, { base = '/', next, locales = ['root', 'pt'] } = {}) {
  const root = normalizeBase(base);
  const all = readBuiltPages(dist);
  const links = checkLinksAndAssets(dist, all, root);
  const broken = [...links.broken];
  let searchDocs = 0;

  const parts =
    next === undefined
      ? [{ directory: dist, built: all, base: root }]
      : [
          { directory: dist, built: without(all, next), base: root, not: `${root}${next}` },
          { directory: join(dist, next), built: readBuiltPages(join(dist, next)), base: `${root}${next}` },
        ];

  for (const part of parts) {
    const search = await checkSearchIndexes(part.directory, part.built, part.base, locales, part.not);
    searchDocs += search.searchDocs;
    broken.push(...checkLocales(part.built, part.base, locales), ...search.broken);
  }

  return { broken, count: links.count, assets: links.assets, pages: links.pages, searchDocs };
}

/** `built` without what is under the folder `prefix`. */
function without({ files, pages, anchors }, prefix) {
  const kept = ([page]) => !page.startsWith(prefix);

  return {
    files: files.filter((file) => !file.startsWith(prefix)),
    pages: new Map([...pages].filter(kept)),
    anchors: new Map([...anchors].filter(kept)),
  };
}

function checkLinksAndAssets(dist, { pages, anchors }, base) {
  const broken = [];
  let count = 0;
  let assets = 0;

  for (const [page, html] of pages) {
    for (const href of attributes(html, /<a\s[^>]*?href="([^"]*)"/g)) {
      if (EXTERNAL.test(href)) {
        continue;
      }

      count += 1;
      const issue = checkPageLink(dist, pages, anchors, page, href, base);
      if (issue !== null) {
        broken.push({ page, href, reason: issue });
      }
    }

    const assetUrls = [
      ...attributes(html, /<link\s[^>]*?href="([^"]*)"/g),
      ...attributes(html, /<script\s[^>]*?src="([^"]*)"/g),
      ...attributes(html, /<img\s[^>]*?src="([^"]*)"/g),
    ];

    for (const url of assetUrls) {
      if (!url || EXTERNAL.test(url)) {
        continue;
      }

      assets += 1;
      const issue = checkAssetUrl(dist, page, url, base);
      if (issue !== null) {
        broken.push({ page, href: url, reason: issue });
      }
    }
  }

  return { broken, count, assets, pages: pages.size };
}

function checkLocales({ pages }, base, locales) {
  const broken = [];
  const entries = locales.map((locale) => ({
    locale,
    homeFile: locale === 'root' ? 'index.html' : `${locale}/index.html`,
    href: locale === 'root' ? base : `${base}${locale}/`,
  }));

  for (const current of entries) {
    const html = pages.get(current.homeFile);
    if (html === undefined) {
      broken.push({
        page: current.homeFile,
        href: current.href,
        reason: `missing home page for locale "${current.locale}"`,
      });
      continue;
    }

    const links = new Set(attributes(html, /<a\s[^>]*?href="([^"]*)"/g));

    for (const other of entries) {
      if (other.locale === current.locale) {
        continue;
      }

      if (!links.has(other.href)) {
        broken.push({
          page: current.homeFile,
          href: other.href,
          reason: `locale "${current.locale}" home page has no link to ${other.href}`,
        });
      }
    }
  }

  return broken;
}

async function checkSearchIndexes(dist, { files, pages, anchors }, base, locales, not) {
  const broken = [];
  let searchDocs = 0;

  for (const locale of locales) {
    const pattern = new RegExp(`^assets/chunks/@localSearchIndex${locale}\\.[^/]+\\.js$`);
    const chunk = files.find((file) => pattern.test(file));

    if (chunk === undefined) {
      broken.push({
        page: 'assets/chunks',
        href: `@localSearchIndex${locale}`,
        reason: `missing local search index for locale "${locale}"`,
      });
      continue;
    }

    const index = await loadSearchIndex(join(dist, chunk));
    if (index === null) {
      broken.push({ page: chunk, href: chunk, reason: 'unreadable local search index payload' });
      continue;
    }

    const expectedPrefix = locale === 'root' ? base : `${base}${locale}/`;
    const ids = Object.values(index.documentIds ?? {});

    if (ids.length === 0) {
      broken.push({ page: chunk, href: expectedPrefix, reason: `local search index for "${locale}" is empty` });
      continue;
    }

    for (const id of ids) {
      searchDocs += 1;

      if (not !== undefined && id.startsWith(not)) {
        broken.push({ page: chunk, href: id, reason: `search entry of ${not}` });
        continue;
      }

      if (!id.startsWith(expectedPrefix)) {
        broken.push({ page: chunk, href: id, reason: `search entry outside ${expectedPrefix}` });
        continue;
      }

      const issue = checkPageLink(dist, pages, anchors, 'index.html', id, base);
      if (issue !== null) {
        broken.push({ page: chunk, href: id, reason: `search entry: ${issue}` });
      }
    }
  }

  return { broken, searchDocs };
}

function readBuiltPages(dist) {
  const files = readdirSync(dist, { recursive: true })
    .map((file) => file.replaceAll('\\', '/'))
    .sort();

  const pages = new Map(
    files.filter((file) => file.endsWith('.html')).map((file) => [file, readFileSync(join(dist, file), 'utf8')]),
  );

  const anchors = new Map(
    [...pages].map(([page, html]) => [page, new Set(attributes(html, /\sid="([^"]*)"/g))]),
  );

  return { files, pages, anchors };
}

function checkPageLink(dist, pages, anchors, page, href, base) {
  const [rawPath, fragment] = href.split('#');
  const decodedPath = safeDecode(rawPath);

  if (decodedPath === null) {
    return 'malformed percent-encoding';
  }

  const resolved = targetOf(page, decodedPath, base);
  if (resolved.error) {
    return resolved.error;
  }

  const target = resolved.target;

  if (!pages.has(target) && !isExistingFile(join(dist, target))) {
    return 'no such page';
  }

  if (fragment) {
    const decodedFragment = safeDecode(fragment);
    if (decodedFragment === null) {
      return 'malformed anchor encoding';
    }

    if (anchors.has(target) && !anchors.get(target).has(decodedFragment)) {
      return 'no such anchor';
    }
  }

  return null;
}

function checkAssetUrl(dist, page, url, base) {
  const [rawPath] = url.split(/[?#]/);
  const decodedPath = safeDecode(rawPath);

  if (decodedPath === null) {
    return 'malformed percent-encoding';
  }

  const resolved = targetOf(page, decodedPath, base);
  if (resolved.error) {
    return resolved.error;
  }

  if (!isExistingFile(join(dist, resolved.target))) {
    return 'no such asset';
  }

  return null;
}

/** The file under `dist` that a link or asset of `page` leads to. */
function targetOf(page, path, base) {
  if (path === '') {
    return { target: page };
  }

  let target;
  let trailingSlash;

  if (path.startsWith('/')) {
    const stripped = stripBase(path, base);
    if (stripped === null) {
      return { error: `outside base ${base}` };
    }

    target = posix.join('.', stripped);
    trailingSlash = stripped.endsWith('/');
  } else {
    target = posix.join(posix.dirname(page), path);
    trailingSlash = path.endsWith('/');
  }

  if (target === '..' || target.startsWith('../')) {
    return { error: `outside base ${base}` };
  }

  return { target: target === '.' || trailingSlash ? posix.join(target, 'index.html') : target };
}

function stripBase(path, base) {
  if (base === '/') {
    return path.slice(1);
  }

  const bare = base.slice(0, -1);
  if (path === bare) {
    return '';
  }

  if (path.startsWith(base)) {
    return path.slice(base.length);
  }

  return null;
}

function normalizeBase(base) {
  const withLeading = base.startsWith('/') ? base : `/${base}`;
  return withLeading.endsWith('/') ? withLeading : `${withLeading}/`;
}

function isExistingFile(filePath) {
  return existsSync(filePath) && statSync(filePath).isFile();
}

async function loadSearchIndex(chunkPath) {
  try {
    const module = await import(pathToFileURL(chunkPath).href);
    const payload = module.default;

    if (typeof payload === 'string') {
      return JSON.parse(payload);
    }

    return payload && typeof payload === 'object' ? payload : null;
  } catch {
    return null;
  }
}

function safeDecode(text) {
  try {
    return decodeURIComponent(text);
  } catch {
    return null;
  }
}

function attributes(html, pattern) {
  return [...html.matchAll(pattern)].map((match) => match[1].replaceAll('&quot;', '"').replaceAll('&amp;', '&'));
}
