import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vitepress';
import { githubAnchor, linksOutsideDocs } from './markdown-links.mjs';
import { english, portuguese } from './locales.mjs';

const repository = {
  repositoryRoot: fileURLToPath(new URL('../..', import.meta.url)),
  repositoryUrl: 'https://github.com/danfma/goodb',
};

// The pages that `docs/pt/` has, as the sidebar names them.
const translated = readdirSync(new URL('../pt', import.meta.url), { recursive: true })
  .filter((file) => file.endsWith('.md'))
  .map((file) => file.replaceAll('\\', '/').replace(/\.md$/, ''));

/** A language of Shiki from a TextMate grammar of `tooling/grammar/`. */
function grammar(file, name, aliases) {
  const url = new URL(`../../tooling/grammar/goodbql-textmate/${file}`, import.meta.url);

  return { ...JSON.parse(readFileSync(url, 'utf8')), name, aliases };
}

export default defineConfig({
  title: 'Goodb',
  markdown: {
    languages: [grammar('goodbql.tmLanguage.json', 'goql', ['goodbql', 'dql']), grammar('goml.tmLanguage.json', 'goml')],
    anchor: { slugify: githubAnchor },
    config: (markdown) => markdown.use(linksOutsideDocs, repository),
  },
  locales: {
    root: english(repository),
    pt: portuguese(repository, translated),
  },
  themeConfig: {
    // Most pages have no translation: the language menu goes to the home of the other language,
    // and not to a page that may not exist.
    i18nRouting: false,
    socialLinks: [{ icon: 'github', link: repository.repositoryUrl }],
    search: {
      provider: 'local',
      options: { locales: { pt: { translations: portugueseSearch() } } },
    },
  },
});

function portugueseSearch() {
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
