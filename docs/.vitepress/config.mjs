import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vitepress';
import { translatedPages } from '../markdown/pages.mjs';
import { partFromEnvironment, withPart } from './frame.mjs';
import { githubAnchor, linksOutsideDocs } from './markdown-links.mjs';
import { english, portuguese, portugueseSearch } from './locales.mjs';
import { BASE } from './site.mjs';
import { readVersionNotice } from './version.mjs';

const repository = {
  repositoryRoot: fileURLToPath(new URL('../..', import.meta.url)),
  repositoryUrl: 'https://github.com/danfma/goodb',
};

const versionNotice = readVersionNotice(repository.repositoryRoot);

const docs = fileURLToPath(new URL('..', import.meta.url));

// The pages that `docs/pt/` has, as the sidebar names them.
const translated = translatedPages(docs).map((page) => page.replace(/\.md$/, ''));

/** A language of Shiki from a TextMate grammar of `tooling/grammar/`. */
function grammar(file, name, aliases) {
  const url = new URL(`../../tooling/grammar/goodbql-textmate/${file}`, import.meta.url);

  return { ...JSON.parse(readFileSync(url, 'utf8')), name, aliases };
}

const config = defineConfig({
  title: 'Goodb',
  base: BASE,
  srcExclude: ['diagnostics/examples/**', 'benchmarks/results/**', 'benchmark-reports/**'],
  markdown: {
    // The blocks of SQL inside `.goql` and `.goml` are coloured by `sql`, which is otherwise loaded only
    // when a page with a block of SQL happens to be rendered first.
    languages: ['sql', grammar('goodbql.tmLanguage.json', 'goql', ['goodbql', 'dql']), grammar('goml.tmLanguage.json', 'goml')],
    anchor: { slugify: githubAnchor },
    config: (markdown) => markdown.use(linksOutsideDocs, repository),
  },
  locales: {
    root: english(repository, docs),
    pt: portuguese(repository, docs, translated),
  },
  themeConfig: {
    versionNotice: {
      ...versionNotice,
      repositoryUrl: repository.repositoryUrl,
    },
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

export default withPart(config, partFromEnvironment());
