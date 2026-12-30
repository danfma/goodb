// Browser-safe copy builder for the unreleased-documentation notice shown by the VitePress theme.

const COPY = {
  root: {
    label: 'Version notice',
    switchLabel: 'Documentation version',
    next: 'next',
    lead: 'This is the documentation of the next version.',
    beforeVersion: 'This is the documentation of the next version. The last one published is ',
    afterVersion: ': ',
    linkText: 'read its documentation',
    afterLink: '.',
    diagnosticEntry: 'This diagnostic may be different in the published version.',
    diagnosticIndex: 'Diagnostics may be different in the published version.',
  },
  pt: {
    label: 'Aviso de versão',
    switchLabel: 'Versão da documentação',
    next: 'próxima',
    lead: 'Esta é a documentação da próxima versão.',
    beforeVersion: 'Esta é a documentação da próxima versão. A última versão publicada é ',
    afterVersion: ': ',
    linkText: 'leia a documentação dessa versão',
    afterLink: '.',
    diagnosticEntry: 'Este diagnóstico pode ser diferente na versão publicada.',
    diagnosticIndex: 'Os diagnósticos podem ser diferentes na versão publicada.',
  },
};

/**
 * Returns the structured notice content for a page, or `null` when no notice should be displayed. The link
 * goes to `publishedHref`, the page of the published part, or without one to the pages of the tag on GitHub.
 */
export function noticeForPage(versionNotice, { locale = 'root', relativePath = '', publishedHref = null } = {}) {
  if (!versionNotice || !versionNotice.show) {
    return null;
  }

  const strings = COPY[locale] ?? COPY.root;
  const pagePath = stripLocalePrefix(relativePath, locale);
  const diagnosticNote = diagnosticNoteFor(pagePath, strings);
  const onGitHub =
    versionNotice.tag && versionNotice.repositoryUrl
      ? `${versionNotice.repositoryUrl}/tree/${encodeURIComponent(versionNotice.tag)}/docs`
      : null;
  const href = versionNotice.version ? (publishedHref ?? onGitHub) : null;

  return {
    label: strings.label,
    lead: strings.lead,
    beforeVersion: strings.beforeVersion,
    version: href ? versionNotice.version : null,
    afterVersion: strings.afterVersion,
    linkText: strings.linkText,
    href,
    afterLink: strings.afterLink,
    diagnosticNote,
  };
}

/**
 * The two versions that the switch of the top bar links to, from the home page of one language, or `null` for a
 * build that is no part of the site.
 */
export function versionLinks(versions, locale = 'root') {
  if (!versions) {
    return null;
  }

  const strings = COPY[locale] ?? COPY.root;
  const language = locale === 'root' ? '' : `${locale}/`;
  const link = (part, text, base) => ({ text, href: `${base}${language}`, current: versions.current === part });

  return {
    label: strings.switchLabel,
    links: [
      link('published', versions.version, versions.publishedBase),
      link('next', strings.next, versions.nextBase),
    ],
  };
}

function stripLocalePrefix(relativePath, locale) {
  const normalized = relativePath.replaceAll('\\', '/').replace(/^\/+/, '');
  const prefix = locale === 'root' ? '' : `${locale}/`;

  return prefix && normalized.startsWith(prefix) ? normalized.slice(prefix.length) : normalized;
}

function diagnosticNoteFor(pagePath, strings) {
  if (pagePath === 'diagnostics/index.md') {
    return strings.diagnosticIndex;
  }

  if (pagePath.startsWith('diagnostics/')) {
    return strings.diagnosticEntry;
  }

  return null;
}
