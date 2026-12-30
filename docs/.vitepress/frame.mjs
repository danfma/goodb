// What makes a build one of the two parts of the site: its base, the switch between versions, and the
// notice. It also puts the mark of Goodb on every build. The build of the published version puts this file over the pages and the tools of its tag, so it
// imports nothing.
//
// A tag whose configuration imports this file gets the one of the working tree: the names it exports, and the
// global components of the theme, stay for as long as such a tag can be built.

/** The part that `build-site.mjs` asks for, or `null` for any other build. */
export function partFromEnvironment(env = process.env) {
  return env.GOODB_DOCS_PART ? JSON.parse(env.GOODB_DOCS_PART) : null;
}

/**
 * Returns `config` with the mark of Goodb, as the `part` of the site when it is one. `part` has `current` (`published` or `next`), `base`,
 * `publishedBase`, `nextBase`, `version` and `tag`; the published one also has `ref`, the tag or branch of its pages, and
 * the next one `publishedPages`, the HTML files of the published part.
 */
export function withPart(config, part) {
  // A tag whose own configuration calls this already is left as it is.
  if (config.themeConfig?.versions) {
    return config;
  }

  if (part === null) {
    return marked(config, config.base ?? '/');
  }

  const published = part.current === 'published';
  const framed = marked(published ? linkedToRef(config, part.ref) : config, part.base);

  return {
    ...framed,
    base: part.base,
    ...(framed.locales && { locales: withLocaleVersionSwitches(framed.locales) }),
    themeConfig: {
      ...framed.themeConfig,
      nav: withVersionSwitch(framed.themeConfig?.nav),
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

// The files are those of `docs/public/brand`, which `build-site.mjs` puts over a tag too. VitePress adds the
// base to the address of the logo, and not to that of the icon of the tab.
function marked(config, base) {
  return {
    ...config,
    // The note of the folder of the mark is a file of the folder, and not a page.
    srcExclude: [...(config.srcExclude ?? []), 'public/**'],
    head: [...(config.head ?? []), ['link', { rel: 'icon', type: 'image/svg+xml', href: `${base}brand/logo-small.svg` }]],
    themeConfig: {
      ...config.themeConfig,
      // The title of the site is beside it, so it says nothing more.
      logo: { light: '/brand/logo.svg', dark: '/brand/logo-dark.svg', alt: '' },
    },
  };
}

/** The page of the published part that has the same path, or else the home page of its language. */
export function publishedHref(relativePath, { publishedBase, publishedPages }) {
  const page = relativePath.replace(/\.md$/, '.html');
  const home = page.startsWith('pt/') ? 'pt/index.html' : 'index.html';
  const target = [page, home, 'index.html'].find((candidate) => publishedPages.includes(candidate));

  return `${publishedBase}${(target ?? 'index.html').replace(/(^|\/)index\.html$/, '$1')}`;
}

function withVersionSwitch(nav) {
  return [...(nav ?? []), { component: 'VersionSwitch' }];
}

function withLocaleVersionSwitches(locales) {
  return Object.fromEntries(
    Object.entries(locales).map(([name, locale]) => [
      name,
      locale.themeConfig?.nav
        ? { ...locale, themeConfig: { ...locale.themeConfig, nav: withVersionSwitch(locale.themeConfig.nav) } }
        : locale,
    ]),
  );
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
  const rewriteSidebar = (value) =>
    Array.isArray(value)
      ? items(value)
      : Object.fromEntries(
          Object.entries(value).map(([prefix, entry]) => [
            prefix,
            Array.isArray(entry) ? items(entry) : { ...entry, ...(entry.items && { items: items(entry.items) }) },
          ]),
        );

  const edited = (editLink) =>
    ref.startsWith('docs-v') && editLink ? { ...editLink, pattern: editLink.pattern.replace('/edit/main/', `/edit/${ref}/`) } : editLink;
  const themeOf = ({ nav, sidebar, editLink, ...theme }) => ({
    ...theme,
    ...(nav && { nav: items(nav) }),
    ...(editLink && { editLink: edited(editLink) }),
    ...(sidebar && { sidebar: rewriteSidebar(sidebar) }),
  });

  return {
    ...config,
    ...(config.themeConfig && { themeConfig: themeOf(config.themeConfig) }),
    ...(config.locales && {
      locales: Object.fromEntries(
        Object.entries(config.locales).map(([name, locale]) => [
          name,
          locale.themeConfig ? { ...locale, themeConfig: themeOf(locale.themeConfig) } : locale,
        ]),
      ),
    }),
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
