// Reads a file with a TextMate grammar as an editor does: line by line, giving each token its stack of scopes.
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { INITIAL, Registry, parseRawGrammar } = require('vscode-textmate');
const { loadWASM, OnigScanner, OnigString } = require('vscode-oniguruma');

await loadWASM(readFileSync(require.resolve('vscode-oniguruma/release/onig.wasm')));

const files = {
  'source.goodbql': new URL('../goodbql.tmLanguage.json', import.meta.url),
  'source.goodbql.migration': new URL('../goodbql-migration.tmLanguage.json', import.meta.url),
};

const registry = new Registry({
  onigLib: Promise.resolve({
    createOnigScanner: patterns => new OnigScanner(patterns),
    createOnigString: text => new OnigString(text),
  }),
  // 'source.sql' is the editor's own grammar; without it the body of a 'sql' block keeps the scopes given here.
  loadGrammar: async scope => files[scope]
    ? parseRawGrammar(readFileSync(files[scope], 'utf8'), files[scope].pathname)
    : null,
});

export const grammars = {
  goql: await registry.loadGrammar('source.goodbql'),
  goqm: await registry.loadGrammar('source.goodbql.migration'),
};

export const tokenize = (grammar, lines) => {
  let state = INITIAL;

  return lines.map(line => {
    const result = grammar.tokenizeLine(line, state);
    state = result.ruleStack;

    return result.tokens;
  });
};

export const scopesAt = (tokens, column) =>
  tokens.find(token => token.startIndex <= column && column < token.endIndex)?.scopes ?? [];
