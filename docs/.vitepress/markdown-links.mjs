// The guides are written to be read on GitHub. These two rules keep their links working on the site
// without a change to the Markdown.
import { existsSync, statSync } from 'node:fs';
import { join, posix } from 'node:path';

const DOCS = 'docs';

/**
 * The address on GitHub of a link that leaves `docs/`, or `null` for any other link.
 * A link to a file that the repository does not have is an error: the dead-link check of
 * VitePress only looks at pages.
 */
export function outsideDocsUrl(href, page, { repositoryRoot, repositoryUrl }) {
  if (/^([a-z][a-z0-9+.-]*:|\/|#)/i.test(href)) {
    return null;
  }

  // markdown-it percent-encodes the address; the file on disk has its name as it is.
  const [path, ...fragment] = href.split('#');
  const target = posix.join(DOCS, posix.dirname(page), decoded(path, page));

  if (target === DOCS || target.startsWith(`${DOCS}/`)) {
    return null;
  }

  const file = join(repositoryRoot, target);

  if (target.startsWith('../') || !existsSync(file)) {
    throw new Error(`Dead link in ${DOCS}/${page}: ${href}`);
  }

  const view = statSync(file).isDirectory() ? 'tree' : 'blob';
  const anchor = fragment.length === 0 ? '' : `#${fragment.join('#')}`;

  return `${repositoryUrl}/${view}/main/${encodeURI(target)}${anchor}`;
}

function decoded(path, page) {
  try {
    return decodeURIComponent(path);
  } catch (cause) {
    throw new Error(`Malformed link in ${DOCS}/${page}: ${path}`, { cause });
  }
}

/** A markdown-it plugin that applies {@link outsideDocsUrl} to every link of a page. */
export function linksOutsideDocs(markdown, repository) {
  markdown.core.ruler.push('links-outside-docs', (state) => {
    const links = state.tokens
      .flatMap((token) => token.children ?? [])
      .filter((token) => token.type === 'link_open');

    for (const link of links) {
      const url = outsideDocsUrl(link.attrGet('href'), state.env.relativePath, repository);

      if (url !== null) {
        link.attrSet('href', url);
      }
    }
  });
}

/** The anchor that GitHub gives a heading, so `#fragment` links mean the same in both places. */
export function githubAnchor(heading) {
  return heading
    .toLowerCase()
    .replace(/[^\p{L}\p{M}\p{N}\p{Pc} -]/gu, '')
    .replaceAll(' ', '-');
}
