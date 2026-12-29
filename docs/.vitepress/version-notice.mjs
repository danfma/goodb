// Browser-safe copy builder for the unreleased-documentation notice shown by the VitePress theme.

const COPY = {
  root: {
    label: 'Version notice',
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
 * Returns the structured notice content for a page, or `null` when the site is built at the
 * latest published tag and no notice should be displayed.
 */
export function noticeForPage(versionNotice, { locale = 'root', relativePath = '' } = {}) {
  if (!versionNotice || !versionNotice.show) {
    return null;
  }

  const strings = COPY[locale] ?? COPY.root;
  const pagePath = stripLocalePrefix(relativePath, locale);
  const diagnosticNote = diagnosticNoteFor(pagePath, strings);
  const hasPublished = Boolean(versionNotice.tag && versionNotice.version && versionNotice.repositoryUrl);

  return {
    label: strings.label,
    lead: strings.lead,
    beforeVersion: strings.beforeVersion,
    version: hasPublished ? versionNotice.version : null,
    afterVersion: strings.afterVersion,
    linkText: strings.linkText,
    href: hasPublished
      ? `${versionNotice.repositoryUrl}/tree/${encodeURIComponent(versionNotice.tag)}/docs`
      : null,
    afterLink: strings.afterLink,
    diagnosticNote,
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
