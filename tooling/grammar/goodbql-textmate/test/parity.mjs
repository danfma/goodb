// The TextMate grammar and the Tree-sitter grammar of each language must agree on what each word is. This compares them
// over every .goql and .goqm file of the repository; a difference that stays is listed in differences.txt with its reason.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { grammars, scopesAt, tokenize } from './textmate.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const grammarRoot = join(here, '../..');
const repository = join(grammarRoot, '../..');

const languages = {
  goql: { tree: 'goodbql-tree-sitter', extra: '' },
  goqm: { tree: 'goodbql-migration-tree-sitter', extra: '\n(sql_body) @sql\n' },
};

// The first scope of the token, from the innermost, that says what it is.
const textmateKinds = [
  ['comment.', 'comment'],
  ['string.', 'string'],
  ['keyword.control.', 'keyword'],
  ['keyword.operator.word.', 'keyword'],
  ['keyword.operator.', 'operator'],
  ['variable.other.property.', 'property'],
  ['variable.other.constant.', 'let'],
  ['variable.parameter.', 'parameter'],
  ['variable.other.', 'variable'],
  ['entity.name.type.', 'type'],
  ['entity.name.namespace.', 'group'],
  ['entity.name.function.decorator.', 'annotation'],
  ['entity.name.function.', 'function'],
  ['storage.type.', 'builtin type'],
  ['support.function.', 'builtin function'],
  ['support.constant.', 'constant'],
  ['constant.language.', 'constant'],
  ['constant.numeric.', 'number'],
];

const treeKinds = {
  keyword: 'keyword', operator: 'operator', variable: 'variable', property: 'property', type: 'type',
  'variable.special': 'value', 'type.builtin': 'builtin type', function: 'function', attribute: 'annotation',
  'function.builtin': 'builtin function', 'constant.builtin': 'constant', 'constant.builtin.boolean': 'constant',
  number: 'number', string: 'string', comment: 'comment', sql: 'sql',
};

const textmateKind = scopes => {
  // A body of SQL is the SQL grammar's: whatever it says a word is, to both grammars of GoodbQL it is SQL.
  if (scopes.includes('meta.embedded.block.sql')) {
    return 'sql';
  }

  for (const scope of [...scopes].reverse()) {
    const found = textmateKinds.find(([prefix]) => scope === prefix || scope.startsWith(prefix));

    if (found) {
      return found[1];
    }
  }

  return 'none';
};

// What the highlight query captures in the file. Of the captures of one place the smallest wins, and of those the last
// of the later pattern, as editors and 'tree-sitter highlight' do.
const captures = (language, file, scratch) => {
  const { tree, extra } = languages[language];
  const query = join(scratch, `${language}.scm`);

  writeFileSync(query, readFileSync(join(grammarRoot, tree, 'src/highlights.scm'), 'utf8') + extra);

  const output = execFileSync('tree-sitter', ['query', query, file], {
    cwd: join(grammarRoot, tree),
    encoding: 'utf8',
    maxBuffer: 64 * 1024 * 1024,
    stdio: ['ignore', 'pipe', 'inherit'],
  });

  const found = [];
  let pattern = 0;

  for (const line of output.split('\n')) {
    const header = line.match(/^\s*pattern: (\d+)/);
    const capture = line.match(/capture: (?:\d+ - )?([\w.]+), start: \((\d+), (\d+)\), end: \((\d+), (\d+)\)/);

    if (header) {
      pattern = Number(header[1]);
    } else if (capture) {
      const [, name, startRow, startColumn, endRow, endColumn] = capture;

      found.push({ name, pattern, start: [+startRow, +startColumn], end: [+endRow, +endColumn] });
    }
  }

  return found;
};

const isBefore = (a, b) => a[0] < b[0] || (a[0] === b[0] && a[1] <= b[1]);
const isWithin = (inner, outer) => isBefore(outer.start, inner.start) && isBefore(inner.end, outer.end);

const treeKindAt = (found, row, start, end) => {
  const place = { start: [row, start], end: [row, end] };
  let best;

  for (const capture of found) {
    if (!isWithin(place, capture)) {
      continue;
    }

    const isSmaller = best && isWithin(capture, best) && !isWithin(best, capture);
    const isLater = best && isWithin(best, capture) && isWithin(capture, best) && capture.pattern >= best.pattern;

    if (!best || isSmaller || isLater) {
      best = capture;
    }
  }

  return best ? treeKinds[best.name] ?? best.name : 'none';
};

// Both say the same: where one grammar has a finer scope than the captures of the other.
const agree = (tree, textmate) =>
  tree === textmate
  // The queries have one capture for every name of a value. TextMate knows a 'let' and a 'with' where they are declared,
  // and leaves a name that it cannot tell from that of a row, as after the ':' of a choice, without a colour.
  || (tree === 'value' && ['parameter', 'let', 'variable'].includes(textmate))
  // A group is a property of the session to the queries, and a namespace to a theme.
  || (tree === 'property' && textmate === 'group');

const differencesOf = (path, scratch) => {
  const language = path.endsWith('.goqm') ? 'goqm' : 'goql';
  const lines = readFileSync(join(repository, path), 'utf8').split(/\r?\n/);
  const found = captures(language, join(repository, path), scratch);
  const tokens = tokenize(grammars[language], lines);

  return lines.flatMap((line, row) => [...line.matchAll(/[A-Za-z_][A-Za-z0-9_]*/g)].flatMap(word => {
    // The CLI counts bytes, and TextMate the units of a JavaScript string.
    const start = Buffer.byteLength(line.slice(0, word.index));
    const tree = treeKindAt(found, row, start, start + word[0].length);
    const textmate = textmateKind(scopesAt(tokens[row], word.index));

    return agree(tree, textmate)
      ? []
      : [{ path, row: row + 1, column: word.index + 1, word: word[0], tree, textmate, line: line.trim() }];
  }));
};

const files = () => execFileSync('git', ['-C', repository, 'ls-files', '-z', '-c', '-o', '--exclude-standard', '*.goql', '*.goqm'],
  { encoding: 'utf8' })
  .split('\0')
  // The corpus of a tree-sitter grammar is not a file of the language.
  .filter(path => path && !path.includes('/test/corpus/'))
  .sort();

// 'path:word:tree:textmate:count' of each line that differences.txt keeps, so that one more of the same is told; what
// follows '#' says why.
const kept = () => new Set(readFileSync(join(here, 'differences.txt'), 'utf8')
  .split('\n')
  .map(line => line.split('#')[0].trim())
  .filter(Boolean));

const scratch = mkdtempSync(join(tmpdir(), 'goodbql-parity-'));

try {
  const sources = files();
  const differences = sources.flatMap(path => differencesOf(path, scratch));
  const keyOf = x => `${x.path}:${x.word}:${x.tree}:${x.textmate}`;
  const counts = new Map();

  for (const x of differences) {
    counts.set(keyOf(x), (counts.get(keyOf(x)) ?? 0) + 1);
  }

  const counted = key => `${key}:${counts.get(key)}`;
  const allowed = kept();
  const unexplained = differences.filter(x => !allowed.has(counted(keyOf(x))));
  const found = new Set([...counts.keys()].map(counted));
  const stale = [...allowed].filter(line => !found.has(line));

  for (const x of unexplained) {
    console.log(`${x.path}:${x.row}:${x.column} '${x.word}' is ${x.tree} to tree-sitter and ${x.textmate} to TextMate: ${x.line}`);
  }

  for (const line of stale) {
    console.log(`differences.txt lists what is not so, or not that many times: ${line}`);
  }

  console.log(`${sources.length} files compared, ${differences.length - unexplained.length} explained differences, `
    + `${unexplained.length} unexplained`);

  process.exitCode = sources.length && !unexplained.length && !stale.length ? 0 : 1;
} finally {
  rmSync(scratch, { recursive: true, force: true });
}
