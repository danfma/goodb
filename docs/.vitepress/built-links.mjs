// VitePress fails on a link to a page that does not exist, and does not check `#fragment` anchors,
// asset paths under `base`, language links, or local search index entries. This reads the built
// site under `dist` and verifies all of them.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, posix } from 'node:path';

const EXTERNAL = /^([a-z][a-z0-9+.-]*:|\/\/)/i;

/**
 * Checks all internal `<a href>` links and local assets (`<link href>`, `<script src>`, `<img src>`)
 * of the built pages under `dist`, enforcing that root-relative URLs stay under `base`.
 */
export function brokenLinks(dist, { base = '/' } = {}) {
  const normalizedBase = normalizeBase(base);
  const { pages, anchors } = readBuiltPages(dist);
  const broken = [];
  let count = 0;
  let assets = 0;

  for (const [page, html] of pages) {
    for (const href of attributes(html, /<a\s[^>]*?href="([^"]*)"/g)) {
      if (EXTERNAL.test(href)) {
        continue;
      }

      count += 1;
      const issue = checkPageLink(dist, pages, anchors, page, href, normalizedBase);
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
      const issue = checkAssetUrl(dist, page, url, normalizedBase);
      if (issue !== null) {
        broken.push({ page, href: url, reason: issue });
      }
    }
  }

  return { broken, count, assets, pages: pages.size };
}

/**
 * Verifies the entire built site under `base`: links, anchors, assets, both languages (`/` and
 * `/pt/`), and the local search index chunks for each locale.
 */
export function checkBuiltSite(dist, { base = '/', locales = ['root', 'pt'] } = {}) {
  const normalizedBase = normalizeBase(base);
  const { files, pages, anchors } = readBuiltPages(dist);
  const linkReport = brokenLinks(dist, { base: normalizedBase });
  const broken = [...linkReport.broken];

  // Verify both language home pages exist and link to each other under `base`.
  const enHome = pages.get('index.html');
  const ptHome = pages.get('pt/index.html');

  if (enHome === undefined) {
    broken.push({ page: 'index.html', href: normalizedBase, reason: 'missing English home page' });
  } else if (!attributes(enHome, /<a\s[^>]*?href="([^"]*)"/g).includes(`${normalizedBase}pt/`)) {
    broken.push({
      page: 'index.html',
      href: `${normalizedBase}pt/`,
      reason: `English home page has no link to ${normalizedBase}pt/`,
    });
  }

  if (ptHome === undefined) {
    broken.push({ page: 'pt/index.html', href: `${normalizedBase}pt/`, reason: 'missing Portuguese home page' });
  } else if (!attributes(ptHome, /<a\s[^>]*?href="([^"]*)"/g).includes(normalizedBase)) {
    broken.push({
      page: 'pt/index.html',
      href: normalizedBase,
      reason: `Portuguese home page has no link to ${normalizedBase}`,
    });
  }

  // Verify local search index chunks exist for every locale and every indexed URL resolves under `base`.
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

    const index = parseSearchIndex(readFileSync(join(dist, chunk), 'utf8'));
    if (index === null) {
      broken.push({ page: chunk, href: chunk, reason: 'unreadable local search index payload' });
      continue;
    }

    const expectedPrefix = locale === 'root' ? normalizedBase : `${normalizedBase}${locale}/`;
    const ids = Object.values(index.documentIds ?? {});

    if (ids.length === 0) {
      broken.push({ page: chunk, href: expectedPrefix, reason: `local search index for "${locale}" is empty` });
      continue;
    }

    for (const id of ids) {
      searchDocs += 1;

      if (!id.startsWith(expectedPrefix)) {
        broken.push({ page: chunk, href: id, reason: `search entry outside ${expectedPrefix}` });
        continue;
      }

      const issue = checkPageLink(dist, pages, anchors, 'index.html', id, normalizedBase);
      if (issue !== null) {
        broken.push({ page: chunk, href: id, reason: `search entry: ${issue}` });
      }
    }
  }

  return {
    broken,
    count: linkReport.count,
    assets: linkReport.assets,
    pages: linkReport.pages,
    searchDocs,
  };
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

  if (!pages.has(target) && !existsSync(join(dist, target))) {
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

  if (!existsSync(join(dist, resolved.target))) {
    return 'no such asset';
  }

  return null;
}

/** The file under `dist` that a link or asset of `page` leads to. */
function targetOf(page, path, base) {
  if (path === '') {
    return { target: page };
  }

  if (path.startsWith('/')) {
    const stripped = stripBase(path, base);
    if (stripped === null) {
      return { error: `outside base ${base}` };
    }

    const target = posix.join('.', stripped);
    return { target: target === '.' || stripped.endsWith('/') ? posix.join(target, 'index.html') : target };
  }

  const target = posix.join(posix.dirname(page), path);
  return { target: target === '.' || path.endsWith('/') ? posix.join(target, 'index.html') : target };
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

function parseSearchIndex(jsSource) {
  const match = jsSource.match(/=\s*(['"])((?:\\.|(?!\1).)*)\1\s*;/);
  if (!match) {
    return null;
  }

  try {
    // Decode the JS string literal safely by converting single-quoted literal to JSON string.
    const raw = match[1] === '"'
      ? JSON.parse(`"${match[2]}"`)
      : JSON.parse(`"${match[2].replaceAll('\\\'', "'").replaceAll('"', '\\"')}"`);

    return JSON.parse(raw);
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
