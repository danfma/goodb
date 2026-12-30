// Enforces the boundary between the two parts of the site (Issue #120):
// no page of the first part (Use Goodb) names repository build/pack internals, local feeds,
// specification numbers, or `src/` / `tests/` paths.
import assert from 'node:assert/strict';
import { mkdtempSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { loadVersionReport } from '../benchmark-reports/loader.mjs';
import { makeBenchmarkFixture } from '../benchmark-reports/test-fixture.mjs';
import { renderSummaryEmptyMarkdown, renderSummaryMarkdown } from '../benchmarks/summary-render.mjs';
import { englishPages, LOCALE, readPage, translatedPages } from '../markdown/pages.mjs';
import { REDIRECT_STUBS } from './sidebar.mjs';

const docs = fileURLToPath(new URL('..', import.meta.url));
const REDIRECT_STUB_SET = new Set(REDIRECT_STUBS);

const FORBIDDEN = [
  { label: 'Goodb.slnx', pattern: /\bGoodb\.slnx\b/ },
  { label: 'build.sh', pattern: /\bbuild\.sh\b/ },
  { label: 'global.json', pattern: /\bglobal\.json\b/ },
  { label: 'dotnet pack', pattern: /\bdotnet\s+pack\b/i },
  { label: 'local feed', pattern: /\blocal\s+feed\b|\bnuget\.config\b|--add-source\b/i },
  {
    label: 'specification number',
    pattern: /\bspecs\/|\bspec(?:ification)?\s+#?0\d{2}\b|\bfeature\s+0\d{2}\b|\(0\d{2}\)/i,
  },
  { label: 'src/ or tests/ path', pattern: /(?:^|[\s(`"'])(?:src|tests)\//m },
];

function findViolations(text) {
  const findings = [];
  const lines = text.split('\n');

  for (let i = 0; i < lines.length; i += 1) {
    for (const rule of FORBIDDEN) {
      if (rule.pattern.test(lines[i])) {
        findings.push(`line ${i + 1} (${rule.label}): ${lines[i].trim()}`);
      }
    }
  }

  return findings;
}

function userFacingPages() {
  const en = englishPages(docs).filter((page) => !page.startsWith('contributing/') && !REDIRECT_STUB_SET.has(page));
  const pt = translatedPages(docs)
    .filter((page) => !page.startsWith('contributing/') && !REDIRECT_STUB_SET.has(page))
    .map((page) => `${LOCALE}/${page}`);
  const diagnostics = readdirSync(join(docs, 'diagnostics/examples'))
    .filter((file) => file.endsWith('.md'))
    .sort()
    .map((file) => `diagnostics/examples/${file}`);

  return [...en, ...pt, ...diagnostics];
}

test('audience boundary checker flags every forbidden category', () => {
  const samples = [
    'dotnet build Goodb.slnx',
    './build.sh test',
    'The repository global.json pins the SDK.',
    'dotnet pack -c Release',
    'Configure a local feed in nuget.config.',
    'See specs/031-migration-language/spec.md or Feature 003 or (045).',
    'Open src/Goodb.Core/Session.cs or tests/Goodb.Core.Tests/.',
  ];

  for (const sample of samples) {
    assert.ok(findViolations(sample).length > 0, `expected checker to flag: ${sample}`);
  }

  assert.deepEqual(findViolations('Install Goodb.Provider.Sqlite and check ORM033.'), []);
});

test('no Use Goodb page or diagnostic example names repository internals, local feeds, spec numbers, or src/tests paths', () => {
  const allFindings = [];

  for (const page of userFacingPages()) {
    const violations = findViolations(readPage(docs, page));

    for (const finding of violations) {
      allFindings.push(`docs/${page}: ${finding}`);
    }
  }

  assert.deepEqual(allFindings, []);
});

test('rendered Use Goodb benchmark summary pages satisfy the same audience boundary', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-audience-bench-'));

  try {
    makeBenchmarkFixture(root, '0.1.0-alpha.2', { trial: true, reMeasured: true });
    const report = loadVersionReport(root, '0.1.0-alpha.2');
    const summary = renderSummaryMarkdown(report);
    const empty = renderSummaryEmptyMarkdown();

    assert.match(summary, /Trial run:/);
    assert.match(summary, /Rows marked `†` were re-measured individually/);
    assert.match(summary, /## First call \(process cold start\)/);
    assert.doesNotMatch(summary, /\bundefined\b|\bms ms\b/);
    assert.deepEqual(findViolations(empty), []);
    assert.deepEqual(findViolations(summary), []);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
