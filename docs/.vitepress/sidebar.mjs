// The site has two parts, each with its own sidebar and an entry in the top bar:
// - Use Goodb (`/` and `/pt/`): Start, Guides, Reference, and the Benchmarks summary.
// - Contribute (`/contributing/`): Repository, Design, and the full Benchmarks / raw tables.
//
// In the Portuguese locale, a page without a translation links to the English one and says so.
// A new page is one entry here. Its title is its first heading: `title` shortens one that is too long for
// a menu, and `pt` is the Portuguese title of a page that has no translation yet.
import { LOCALE, pageTitle, readPage } from '../markdown/pages.mjs';

const USE_GOODB_GROUPS = [
  {
    title: 'Start',
    pt: 'Início',
    entries: [{ page: 'getting-started' }, { page: 'status', pt: 'Status das funcionalidades' }],
  },
  {
    title: 'Guides',
    pt: 'Guias',
    entries: [
      { page: 'guides/schema-basics', pt: 'Fundamentos do schema' },
      { page: 'guides/types-and-constraints', pt: 'Tipos, constraints e índices' },
      { page: 'guides/references-and-collections', pt: 'Referências e coleções' },
      { page: 'guides/queries', pt: 'Queries' },
      { page: 'guides/shapes-joins-and-subqueries', pt: 'Shapes, joins e subqueries' },
      { page: 'guides/mutations', pt: 'Mutations' },
      { page: 'guides/sessions-and-transactions', pt: 'Sessões e transações' },
      { page: 'guides/multi-tenancy', title: 'Multi-tenancy', pt: 'Multi-tenancy' },
      { page: 'guides/migrations', pt: 'Migrations' },
      { page: 'guides/testing', pt: 'Testes' },
      { page: 'guides/custom-types-and-database-features', pt: 'Tipos em C# e recursos do banco' },
      { page: 'guides/advanced-units', pt: 'Grupos, coleções, funções e SQL' },
      { page: 'guides/existing-databases', pt: 'Bancos de dados existentes' },
      { page: 'guides/language-server-zed', pt: 'Language server no Zed' },
    ],
  },
  {
    title: 'Reference',
    pt: 'Referência',
    entries: [
      { page: 'guides/naming-and-generated-code', pt: 'Nomes e código gerado' },
      { page: 'diagnostics/index', title: 'Diagnostics', pt: 'Diagnósticos' },
      { file: 'llms.txt', title: 'llms.txt (for coding agents)', pt: 'llms.txt (para agentes de código)' },
    ],
  },
  {
    title: 'Benchmarks',
    pt: 'Benchmarks',
    entries: [{ page: 'benchmarks/index', title: 'Summary', pt: 'Resumo' }],
  },
];

const CONTRIBUTE_GROUPS = [
  {
    title: 'Repository',
    entries: [
      { page: 'contributing/index', title: 'Build, test, and pack' },
      { file: 'AGENTS.md', title: 'AGENTS.md (conventions)' },
      { dir: 'contributing', title: 'contributing/ (code notes)' },
    ],
  },
  {
    title: 'Design',
    entries: [
      { page: 'contributing/architecture' },
      { page: 'contributing/design-decisions' },
      { page: 'contributing/speckit-sources' },
    ],
  },
  {
    title: 'Benchmarks',
    entries: [{ page: 'contributing/benchmarks/index', title: 'Running and raw tables' }],
  },
];

/** Redirect stubs kept so historical URLs keep working without appearing in sidebars or search. */
export const REDIRECT_STUBS = [
  'architecture.md',
  'design-decisions.md',
  'speckit-sources.md',
  'guides/goodbql-schema.md',
  'guides/queries-and-mutations.md',
];

/** The pages that no menu lists: the home page and redirect stubs for moved or split pages. */
export const NOT_IN_THE_SIDEBAR = ['index.md', ...REDIRECT_STUBS];

/**
 * Top navigation entries for each locale: the two parts of the site, Use Goodb and Contribute.
 *
 * @param {'en' | 'pt'} locale
 */
export function nav(locale) {
  if (locale === LOCALE) {
    return [
      { text: 'Usar o Goodb', link: '/pt/getting-started', activeMatch: '^/pt/' },
      { text: 'Contribuir', link: '/contributing/' },
    ];
  }

  return [
    { text: 'Use Goodb', link: '/getting-started', activeMatch: '^/(?!contributing/)' },
    { text: 'Contribute', link: '/contributing/', activeMatch: '^/contributing/' },
  ];
}

/**
 * Multi-sidebar configuration separating Use Goodb from Contribute.
 *
 * @param {object} site `docs` is the folder of the pages, `locale` is `en` or `pt`, and `translated`
 * names the pages of `docs/pt/` without their extension.
 */
export function sidebar(site) {
  if (site.locale === LOCALE) {
    return {
      '/pt/': renderGroups(USE_GOODB_GROUPS, site),
    };
  }

  return {
    '/contributing/': renderGroups(CONTRIBUTE_GROUPS, site),
    '/': renderGroups(USE_GOODB_GROUPS, site),
  };
}

function renderGroups(groups, site) {
  return groups.map((group) => ({
    text: site.locale === LOCALE ? (group.pt ?? group.title) : group.title,
    items: group.entries.map((entry) => item(entry, site)),
  }));
}

function item(entry, { docs, repositoryUrl, locale, translated }) {
  const portuguese = locale === LOCALE;

  if (entry.file !== undefined) {
    return { text: portuguese ? (entry.pt ?? entry.title) : entry.title, link: `${repositoryUrl}/blob/main/${entry.file}` };
  }

  if (entry.dir !== undefined) {
    return { text: portuguese ? (entry.pt ?? entry.title) : entry.title, link: `${repositoryUrl}/tree/main/${entry.dir}` };
  }

  const isTranslated = portuguese && translated.includes(entry.page);

  const title = isTranslated
    ? heading(docs, `${LOCALE}/${entry.page}`)
    : ((portuguese ? entry.pt : entry.title) ?? heading(docs, entry.page));

  const note = portuguese && !isTranslated ? ' (em inglês)' : '';
  const normalized = entry.page === 'index' ? '' : entry.page.replace(/\/index$/, '/');
  const link = `${isTranslated ? `/${LOCALE}` : ''}/${normalized}`;
  return { text: `${title}${note}`, link };
}

function heading(docs, page) {
  const title = pageTitle(readPage(docs, `${page}.md`));

  if (title === undefined) {
    throw new Error(`docs/${page}.md has no level 1 heading: give its entry a title in the sidebar`);
  }

  return title;
}
