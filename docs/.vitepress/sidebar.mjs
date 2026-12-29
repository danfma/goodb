// The sidebar groups the pages in the manner of the reading paths of `docs/index.md`, as Start, Guides,
// Reference and Project, and not in the order that page lists them. The two locales have the same pages;
// in the Portuguese one, a page without a translation links to the English one and says so.
//
// A new page is one entry here. Its title is its first heading: `title` shortens one that is too long for
// a menu, and `pt` is the Portuguese title of a page that has no translation yet.
import { LOCALE, pageTitle, readPage } from '../markdown/pages.mjs';

const GROUPS = [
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
    title: 'Project',
    pt: 'Projeto',
    entries: [
      { page: 'architecture', pt: 'Arquitetura' },
      { page: 'design-decisions', pt: 'Decisões de design' },
      { page: 'speckit-sources', pt: 'Fontes do SpecKit' },
      { page: 'benchmarks/index', title: 'Benchmarks', pt: 'Benchmarks' },
    ],
  },
];

/** The pages that no menu lists: the home page and redirect stubs for split guides. */
export const NOT_IN_THE_SIDEBAR = ['index.md', 'guides/goodbql-schema.md', 'guides/queries-and-mutations.md'];

/**
 * @param {object} site `docs` is the folder of the pages, `locale` is `en` or `pt`, and `translated`
 * names the pages of `docs/pt/` without their extension.
 */
export function sidebar(site) {
  return GROUPS.map((group) => ({
    text: site.locale === LOCALE ? group.pt : group.title,
    items: group.entries.map((entry) => item(entry, site)),
  }));
}

function item(entry, { docs, repositoryUrl, locale, translated }) {
  const portuguese = locale === LOCALE;

  if (entry.file !== undefined) {
    return { text: portuguese ? entry.pt : entry.title, link: `${repositoryUrl}/blob/main/${entry.file}` };
  }

  const isTranslated = portuguese && translated.includes(entry.page);

  const title = isTranslated
    ? heading(docs, `${LOCALE}/${entry.page}`)
    : ((portuguese ? entry.pt : entry.title) ?? heading(docs, entry.page));

  const note = portuguese && !isTranslated ? ' (em inglês)' : '';
  const link = `${isTranslated ? `/${LOCALE}` : ''}/${entry.page}`;
  return { text: `${title}${note}`, link };
}

function heading(docs, page) {
  const title = pageTitle(readPage(docs, `${page}.md`));

  if (title === undefined) {
    throw new Error(`docs/${page}.md has no level 1 heading: give its entry a title in the sidebar`);
  }

  return title;
}
