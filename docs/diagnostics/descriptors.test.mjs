import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { readDescriptors } from './descriptors.mjs';

const repositoryRoot = fileURLToPath(new URL('../..', import.meta.url));

test('reads every ORM descriptor from C# sources with expanded constants and help links', () => {
  const descriptors = readDescriptors(repositoryRoot);
  const byId = new Map(descriptors.map((d) => [d.id, d]));

  assert.ok(descriptors.length >= 270, `expected at least 270 unique ORM IDs, got ${descriptors.length}`);

  const orm003 = byId.get('ORM003');
  assert.ok(orm003);
  assert.equal(orm003.severity, 'Error');
  assert.equal(orm003.helpLinkUri, 'https://danfma.github.io/goodb/diagnostics/ORM003');
  assert.match(orm003.variants[0].messageFormat, /String, Char, Byte/);

  const orm013 = byId.get('ORM013');
  assert.ok(orm013);
  assert.equal(orm013.variants.length, 4);

  const orm043 = byId.get('ORM043');
  assert.ok(orm043);
  assert.ok(orm043.variants.length >= 2);
  assert.match(orm043.variants[0].messageFormat, /declared in more than one module/);

  const orm585 = byId.get('ORM585');
  assert.ok(orm585);
  assert.equal(orm585.severity, 'Warning');
  assert.match(orm585.variants[0].messageFormat, /atomic/);
});
