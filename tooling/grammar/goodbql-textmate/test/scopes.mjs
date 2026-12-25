// Tests that name the scope of a word, written as tree-sitter's highlight tests are: in a comment under a line,
// '^ scope' is about the column of the caret and '<- scope' about that of the comment mark. The scope is written without
// the suffix of the language. A file is '<name>.<goql|goqm>.scopes', so that no tool takes it for a source.
import { readdirSync, readFileSync } from 'node:fs';
import { grammars, scopesAt, tokenize } from './textmate.mjs';

const assertion = /^(\s*)(#|\/\/)\s*(\^|<-)\s*([\w.-]+)\s*$/;
const text = source => source.split('\n').filter(line => !assertion.test(line));
// What begins as an assertion and is none would otherwise be read as a line of the source.
const assertionMark = /^\s*(#|\/\/)\s*(\^|<-|!)/;

// The tests of tree-sitter whose text is read here too.
const sharedTexts = {
  'schema.goql.scopes': '../../goodbql-tree-sitter/test/highlight/schema.goql',
  'units.goql.scopes': '../../goodbql-tree-sitter/test/highlight/units.goql',
  'words.goqm.scopes': '../../goodbql-migration-tree-sitter/test/highlight/words.goqm',
};

let failures = 0;
let total = 0;

const fail = message => {
  console.log(message);
  failures++;
};

const files = readdirSync(new URL('.', import.meta.url)).filter(name => name.endsWith('.scopes')).sort();

for (const file of files) {
  const [, language] = file.match(/\.(goql|goqm)\.scopes$/);
  const source = readFileSync(new URL(file, import.meta.url), 'utf8');
  const lines = source.split('\n');
  // The assertions are taken out before reading: inside a body of SQL a '//' opens no comment.
  const tokens = tokenize(grammars[language], text(source));
  const shared = sharedTexts[file] && new URL(sharedTexts[file], import.meta.url);
  const before = total;

  if (shared && text(source).join('\n') !== text(readFileSync(shared, 'utf8')).join('\n')) {
    fail(`${file}: its text is no longer that of ${shared.pathname}`);
  }

  let read = -1;
  let subject = -1;

  lines.forEach((line, row) => {
    const match = line.match(assertion);

    if (!match && assertionMark.test(line)) {
      fail(`${file}:${row + 1}: not an assertion: ${line.trim()}`);
    }

    if (!match) {
      subject = row;
      read++;

      return;
    }

    const [, indent, , mark, expected] = match;
    const column = mark === '<-' ? indent.length : line.indexOf('^');
    const scopes = read < 0 ? [] : scopesAt(tokens[read], column);
    total++;

    if (!scopes.some(scope => [expected, `${expected}.goodbql`, `${expected}.sql`].includes(scope))) {
      fail(`${file}:${row + 1}: expected ${expected} at ${subject + 1}:${column + 1}, found ${scopes.slice(1).join(' ') || 'none'}`);
    }
  });

  if (total === before) {
    fail(`${file}: no assertion`);
  }
}

for (const name of Object.keys(sharedTexts).filter(name => !files.includes(name))) {
  fail(`${name}: missing`);
}

console.log(`${files.length} files, ${total} scope assertions, ${failures} failures`);
process.exitCode = total && !failures ? 0 : 1;
