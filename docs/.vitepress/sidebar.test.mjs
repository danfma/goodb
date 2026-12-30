import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { englishPages, translatedPages } from '../markdown/pages.mjs';
import { english, portuguese } from './locales.mjs';
import { NOT_IN_THE_SIDEBAR } from './sidebar.mjs';

const docs = fileURLToPath(new URL('..', import.meta.url));
const repository = { repositoryRoot: join(docs, '..'), repositoryUrl: 'https://example.test/repo' };
const translated = translatedPages(docs).map((page) => page.replace(/\.md$/, ''));

const locales = {
  en: english(repository, docs),
  pt: portuguese(repository, docs, translated),
};

function sidebarGroups(value) {
  return Array.isArray(value) ? value : Object.values(value).flat();
}

function items(entries) {
  return entries.flatMap((entry) => [entry, ...items(entry.items ?? [])]);
}

function fileOf(link) {
  if (link.startsWith(repository.repositoryUrl)) {
    const rest = link.slice(repository.repositoryUrl.length);
    const relative = rest.replace(/^\/(?:blob|tree)\/main\//, '');

    return join(repository.repositoryRoot, relative);
  }

  const normalized = link.endsWith('/') ? `${link}index` : link;

  return join(docs, `${normalized.slice(1)}.md`);
}

for (const [name, locale] of Object.entries(locales)) {
  const listed = items(sidebarGroups(locale.themeConfig.sidebar));
  const links = listed.flatMap((item) => (item.link === undefined ? [] : [item.link]));

  test(`${name}: every link of the sidebar and top nav is an existing file or folder`, () => {
    const navLinks = (locale.themeConfig.nav ?? []).flatMap((item) => (item.link === undefined ? [] : [item.link]));

    assert.deepEqual(
      [...links, ...navLinks].filter((link) => !existsSync(fileOf(link))),
      [],
    );
  });

  test(`${name}: top bar has the two parts (Use Goodb and Contribute)`, () => {
    const labels = (locale.themeConfig.nav ?? []).map((item) => item.text);

    assert.deepEqual(labels, name === 'pt' ? ['Usar o Goodb', 'Contribuir'] : ['Use Goodb', 'Contribute']);
  });

  test(`${name}: every entry has a title`, () => {
    assert.deepEqual(
      listed.filter((item) => !item.text || item.text.startsWith('undefined')),
      [],
    );
  });
}

test('en: every English page is in one of the two sidebars, or excluded from them by name', () => {
  const listed = items(sidebarGroups(locales.en.themeConfig.sidebar));
  const pages = listed
    .flatMap((item) => (item.link === undefined || item.link.startsWith(repository.repositoryUrl) ? [] : [item.link]))
    .map((link) => {
      const normalized = link.endsWith('/') ? `${link}index` : link;

      return `${normalized.replace(/^\/(pt\/)?/, '')}.md`;
    });

  assert.deepEqual(
    englishPages(docs).filter((page) => !pages.includes(page) && !NOT_IN_THE_SIDEBAR.includes(page)),
    [],
  );
});

test('en: Use Goodb sidebar and Contribute sidebar stay separated', () => {
  const useGoodbLinks = items(locales.en.themeConfig.sidebar['/']).flatMap((item) =>
    item.link?.startsWith('/') ? [item.link] : [],
  );
  const contributeLinks = items(locales.en.themeConfig.sidebar['/contributing/']).flatMap((item) =>
    item.link?.startsWith('/') ? [item.link] : [],
  );

  assert.deepEqual(
    useGoodbLinks.filter((link) => link.startsWith('/contributing/')),
    [],
  );
  assert.deepEqual(
    contributeLinks.filter((link) => !link.startsWith('/contributing/')),
    [],
  );
});

test('en and pt: index pages use trailing-slash links so VitePress marks them active', () => {
  const allLinks = Object.values(locales)
    .flatMap((locale) => items(sidebarGroups(locale.themeConfig.sidebar)))
    .flatMap((item) => (item.link?.startsWith('/') ? [item.link] : []));

  assert.deepEqual(
    allLinks.filter((link) => link.endsWith('/index')),
    [],
  );
});

test('pt: sidebar mirrors Use Goodb entries and has no Portuguese contributing tree', () => {
  const enUseGoodb = items(locales.en.themeConfig.sidebar['/'])
    .filter((item) => item.link !== undefined)
    .map((item) => item.link);
  const ptUseGoodb = items(locales.pt.themeConfig.sidebar['/pt/'])
    .filter((item) => item.link !== undefined)
    .map((item) => item.link.replace(/^\/pt\//, '/'));

  assert.deepEqual(ptUseGoodb, enUseGoodb);
  assert.equal(existsSync(join(docs, 'pt/contributing')), false);
});
