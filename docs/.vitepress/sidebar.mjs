// The sidebar groups the pages in the manner of the reading paths of `docs/index.md`, as Start, Guides,
// Reference and Project, and not in the order that page lists them. The two locales have the same pages;
// in the Portuguese one, a page without a translation links to the English one and says so.

const GROUPS = [
  { title: 'start', pages: ['getting-started', 'status'] },
  {
    title: 'guides',
    pages: [
      'guides/goodbql-schema',
      'guides/queries-and-mutations',
      'guides/sessions-and-transactions',
      'guides/multi-tenancy',
      'guides/migrations',
      'guides/existing-databases',
      'guides/language-server-zed',
    ],
  },
  { title: 'reference', pages: ['guides/naming-and-generated-code', 'llms'] },
  { title: 'project', pages: ['architecture', 'design-decisions', 'speckit-sources', 'benchmarks'] },
];

const BENCHMARKS = [
  'InsertParentAndChild',
  'InsertParentAndTwoChildren',
  'ReadByKey',
  'ReadManyRows',
  'ReadNested',
  'UpdateByKey',
];

const SQLITE_BENCHMARKS = ['DeleteBenchmarks', 'FilteredReadBenchmarks', 'InsertBenchmarks', 'ReadByKeyBenchmarks', 'UpdateBenchmarks'];

function benchmarkTables() {
  return [
    ...BENCHMARKS.map((name) => ({ text: `PostgreSQL: ${name}`, link: `/benchmarks/postgresql/${name}` })),
    ...SQLITE_BENCHMARKS.map((name) => ({
      text: `SQLite: ${name}`,
      link: `/benchmarks/Goodb.Benchmarks.Benchmarks.${name}-report-github`,
    })),
  ];
}

export function sidebar({ repositoryUrl, titles, pages, translated, prefix, untranslatedNote }) {
  function item(page) {
    if (page === 'llms') {
      return { text: pages[page], link: `${repositoryUrl}/blob/main/llms.txt` };
    }

    const isTranslated = translated.includes(page);
    const note = isTranslated || untranslatedNote === undefined ? '' : ` (${untranslatedNote})`;
    const link = `${isTranslated ? prefix : '/'}${page === 'benchmarks' ? 'benchmarks/README' : page}`;

    if (page === 'benchmarks') {
      return { text: `${pages[page]}${note}`, collapsed: true, link, items: benchmarkTables() };
    }

    return { text: `${pages[page]}${note}`, link };
  }

  return GROUPS.map((group) => ({ text: titles[group.title], items: group.pages.map(item) }));
}
