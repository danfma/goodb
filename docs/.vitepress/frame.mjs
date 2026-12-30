// What makes a build one of the two parts of the site: its base, the switch between versions, and the
// notice. The build of the published version puts this file over the pages and the tools of its tag, so it
// imports nothing.
//
// A tag whose configuration imports this file gets the one of the working tree: the names it exports, and the
// global components of the theme, stay for as long as such a tag can be built.

/** The part that `build-site.mjs` asks for, or `null` for any other build. */
export function partFromEnvironment(env = process.env) {
  return env.GOODB_DOCS_PART ? JSON.parse(env.GOODB_DOCS_PART) : null;
}

/**
 * Returns `config` as the `part` of the site. `part` has `current` (`published` or `next`), `base`,
 * `publishedBase`, `nextBase`, `version` and `tag`; the published one also has `ref`, the tag or branch of its pages, and
 * the next one `publishedPages`, the HTML files of the published part.
 */
export function withPart(config, part) {
  // A tag whose own configuration calls this already is left as it is.
  if (part === null || config.themeConfig?.versions) {
    return config;
  }

  const published = part.current === 'published';
  const framed = published ? linkedToRef(config, part.ref) : config;

  return {
    ...framed,
    base: part.base,
    themeConfig: {
      ...framed.themeConfig,
      nav: [...(framed.themeConfig?.nav ?? []), { component: 'VersionSwitch' }],
      versions: {
        current: part.current,
        version: part.version,
        publishedBase: part.publishedBase,
        nextBase: part.nextBase,
      },
      versionNotice: published
        ? { show: false }
        : { show: true, tag: part.tag, version: part.version },
    },
    ...(published ? {} : { transformPageData: linkToPublished(framed.transformPageData, part) }),
  };
}

/** The page of the published part that has the same path, or else the home page of its language. */
export function publishedHref(relativePath, { publishedBase, publishedPages }) {
  const page = relativePath.replace(/\.md$/, '.html');
  const home = page.startsWith('pt/') ? 'pt/index.html' : 'index.html';
  const target = [page, home, 'index.html'].find((candidate) => publishedPages.includes(candidate));

  return `${publishedBase}${(target ?? 'index.html').replace(/(^|\/)index\.html$/, '$1')}`;
}

function linkToPublished(transform, part) {
  return async (pageData, context) => ({
    ...(await transform?.(pageData, context)),
    publishedHref: publishedHref(pageData.relativePath, part),
  });
}

// The pages link to files of the repository on `main`, which may no longer be what the published version has.
// Pages are edited on `main`, except those of a branch `docs-v<version>`, which are edited there.
function linkedToRef(config, ref) {
  const toRef = (href) => href.replace(/^(https:\/\/github\.com\/danfma\/goodb\/(?:blob|tree))\/main\//, `$1/${ref}/`);
  const items = (entries) =>
    entries?.map((entry) => ({
      ...entry,
      ...(entry.link && { link: toRef(entry.link) }),
      ...(entry.items && { items: items(entry.items) }),
    }));

  const edited = (editLink) =>
    ref.startsWith('docs-v') && editLink ? { ...editLink, pattern: editLink.pattern.replace('/edit/main/', `/edit/${ref}/`) } : editLink;
  const themeOf = ({ sidebar, editLink, ...theme }) => ({
    ...theme,
    ...(editLink && { editLink: edited(editLink) }),
    ...(sidebar && { sidebar: Array.isArray(sidebar) ? items(sidebar) : sidebar }),
  });

  return {
    ...config,
    locales: Object.fromEntries(
      Object.entries(config.locales ?? {}).map(([name, locale]) => [
        name,
        locale.themeConfig ? { ...locale, themeConfig: themeOf(locale.themeConfig) } : locale,
      ]),
    ),
    markdown: {
      ...config.markdown,
      config: (markdown) => {
        config.markdown?.config?.(markdown);
        markdown.core.ruler.push('links-to-published-ref', (state) => {
          for (const token of state.tokens.flatMap((block) => block.children ?? [])) {
            if (token.type === 'link_open') {
              token.attrSet('href', toRef(token.attrGet('href')));
            }
          }
        });
      },
    },
  };
}
