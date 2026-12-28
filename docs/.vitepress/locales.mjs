// What differs between the two languages of the site: the texts of the interface and the sidebar.
import { sidebar } from './sidebar.mjs';

export function english(repository) {
  return {
    label: 'English',
    lang: 'en-US',
    description: 'An AOT-first ORM for .NET, with SQL built at compile time',
    themeConfig: {
      outline: { level: [2, 3] },
      editLink: editLink(repository, 'Edit this page on GitHub'),
      sidebar: sidebar({
        repositoryUrl: repository.repositoryUrl,
        prefix: '/',
        translated: [],
        titles: { start: 'Start', guides: 'Guides', reference: 'Reference', project: 'Project' },
        pages: {
          'getting-started': 'Getting started',
          status: 'Capability status',
          'guides/goodbql-schema': 'GoodbQL schema',
          'guides/queries-and-mutations': 'Queries and mutations',
          'guides/sessions-and-transactions': 'Sessions and transactions',
          'guides/multi-tenancy': 'Multi-tenancy',
          'guides/migrations': 'Migrations',
          'guides/existing-databases': 'Existing databases',
          'guides/language-server-zed': 'Language server in Zed',
          'guides/naming-and-generated-code': 'Naming and generated code',
          llms: 'llms.txt (for coding agents)',
          architecture: 'Architecture',
          'design-decisions': 'Design decisions',
          'speckit-sources': 'SpecKit sources',
          benchmarks: 'Benchmark results',
        },
      }),
    },
  };
}

export function portuguese(repository, translated) {
  return {
    label: 'Português (Brasil)',
    lang: 'pt-BR',
    description: 'Um ORM para .NET com foco em AOT e SQL gerado durante o build',
    themeConfig: {
      outline: { level: [2, 3], label: 'Nesta página' },
      editLink: editLink(repository, 'Editar esta página no GitHub'),
      docFooter: { prev: 'Página anterior', next: 'Próxima página' },
      darkModeSwitchLabel: 'Aparência',
      lightModeSwitchTitle: 'Mudar para o tema claro',
      darkModeSwitchTitle: 'Mudar para o tema escuro',
      sidebarMenuLabel: 'Menu',
      returnToTopLabel: 'Voltar ao topo',
      langMenuLabel: 'Mudar de idioma',
      skipToContentLabel: 'Pular para o conteúdo',
      sidebar: sidebar({
        repositoryUrl: repository.repositoryUrl,
        prefix: '/pt/',
        translated,
        untranslatedNote: 'em inglês',
        titles: { start: 'Início', guides: 'Guias', reference: 'Referência', project: 'Projeto' },
        pages: {
          'getting-started': 'Primeiros passos',
          status: 'Status das funcionalidades',
          'guides/goodbql-schema': 'Schema em GoodbQL',
          'guides/queries-and-mutations': 'Queries e mutations',
          'guides/sessions-and-transactions': 'Sessões e transações',
          'guides/multi-tenancy': 'Multi-tenancy',
          'guides/migrations': 'Migrations',
          'guides/existing-databases': 'Bancos de dados existentes',
          'guides/language-server-zed': 'Language server no Zed',
          'guides/naming-and-generated-code': 'Nomes e código gerado',
          llms: 'llms.txt (para agentes de código)',
          architecture: 'Arquitetura',
          'design-decisions': 'Decisões de design',
          'speckit-sources': 'Fontes do SpecKit',
          benchmarks: 'Resultados de benchmarks',
        },
      }),
    },
  };
}

export function portugueseSearch() {
  return {
    button: { buttonText: 'Pesquisar', buttonAriaLabel: 'Pesquisar' },
    modal: {
      displayDetails: 'Mostrar a lista detalhada',
      resetButtonTitle: 'Limpar a pesquisa',
      backButtonTitle: 'Fechar a pesquisa',
      noResultsText: 'Nenhum resultado para',
      footer: {
        selectText: 'selecionar',
        selectKeyAriaLabel: 'enter',
        navigateText: 'navegar',
        navigateUpKeyAriaLabel: 'seta para cima',
        navigateDownKeyAriaLabel: 'seta para baixo',
        closeText: 'fechar',
        closeKeyAriaLabel: 'esc',
      },
    },
  };
}

function editLink(repository, text) {
  return { pattern: `${repository.repositoryUrl}/edit/main/docs/:path`, text };
}
