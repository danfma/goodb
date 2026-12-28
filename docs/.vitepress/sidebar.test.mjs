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

function items(entries) {
  return entries.flatMap((entry) => [entry, ...items(entry.items ?? [])]);
}

function fileOf(link) {
  return link.startsWith(repository.repositoryUrl)
    ? join(repository.repositoryRoot, link.slice(`${repository.repositoryUrl}/blob/main/`.length))
    : join(docs, `${link.slice(1)}.md`);
}

for (const [name, locale] of Object.entries(locales)) {
  const listed = items(locale.themeConfig.sidebar);
  const links = listed.flatMap((item) => (item.link === undefined ? [] : [item.link]));

  test(`${name}: every link of the sidebar is a file`, () => {
    assert.deepEqual(
      links.filter((link) => !existsSync(fileOf(link))),
      [],
    );
  });

  test(`${name}: every English page is in the sidebar, or excluded from it by name`, () => {
    const pages = links.map((link) => `${link.replace(/^\/(pt\/)?/, '')}.md`);

    assert.deepEqual(
      englishPages(docs).filter((page) => !pages.includes(page) && !NOT_IN_THE_SIDEBAR.includes(page)),
      [],
    );
  });

  test(`${name}: every entry has a title`, () => {
    assert.deepEqual(
      listed.filter((item) => !item.text || item.text.startsWith('undefined')),
      [],
    );
  });
}
