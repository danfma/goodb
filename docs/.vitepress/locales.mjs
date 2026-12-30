// What differs between the two languages of the site: the texts of the interface, the top bar, and the sidebar.
import { nav, sidebar } from './sidebar.mjs';

export function english(repository, docs) {
  return {
    label: 'English',
    lang: 'en-US',
    description: 'An AOT-first ORM for .NET, with SQL built at compile time',
    themeConfig: {
      nav: nav('en'),
      outline: { level: [2, 3] },
      editLink: editLink(repository, 'Edit this page on GitHub'),
      sidebar: sidebar({ docs, repositoryUrl: repository.repositoryUrl, locale: 'en', translated: [] }),
    },
  };
}

export function portuguese(repository, docs, translated) {
  return {
    label: 'Português (Brasil)',
    lang: 'pt-BR',
    description: 'Um ORM para .NET com foco em AOT e SQL gerado durante o build',
    themeConfig: {
      nav: nav('pt'),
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
      sidebar: sidebar({ docs, repositoryUrl: repository.repositoryUrl, locale: 'pt', translated }),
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
