import assert from 'node:assert/strict';
import { test } from 'node:test';
import { codeBlocks, linkTargets, pageTitle } from './pages.mjs';

const block = (info, content) => ({ info, content });

test('a fence opened on the line of a list item is a block, and the prose after it is not', () => {
  const markdown = '- ```sh\n  one\n  ```\n\nProse.\n\n1. ```goql\n   two\n   ```\n\nMore prose.\n';

  assert.deepEqual(codeBlocks(markdown), [block('sh', 'one\n'), block('goql', 'two\n')]);
});

test('a quoted or deeply indented fence inside a block does not close it', () => {
  const markdown = '```md\n> ```\n    ```\nstill inside\n```\n\nProse.\n';

  assert.deepEqual(codeBlocks(markdown), [block('md', '> ```\n    ```\nstill inside\n')]);
});

test('tilde fences, nested fences and fences in quotes are read', () => {
  const markdown = '~~~\n```\na\n~~~\n\n````md\n```\nb\n```\n````\n\n> ```goml\n> c\n> ```\n';

  assert.deepEqual(codeBlocks(markdown), [block('', '```\na\n'), block('md', '```\nb\n```\n'), block('goml', 'c\n')]);
});

test('the title is the text of the first heading of level 1', () => {
  assert.equal(pageTitle('```sh\n# not this\n```\n\n## Nor this\n\n# The `goodb` command\n'), 'The goodb command');
  assert.equal(pageTitle('No heading.\n'), undefined);
});

test('links in code are not links', () => {
  assert.deepEqual(linkTargets('[a](a%20b.md) `[b](b.md)`\n\n```\n[c](c.md)\n```\n'), ['a%20b.md']);
});
