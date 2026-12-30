// Tests for the Use Goodb benchmark summary route (`docs/benchmarks/`).
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { loadVersionReport } from '../benchmark-reports/loader.mjs';
import { makeBenchmarkFixture } from '../benchmark-reports/test-fixture.mjs';
import { buildBenchmarkRedirectPaths } from './[version].paths.mjs';
import { renderSummaryEmptyMarkdown, renderSummaryMarkdown } from './summary-render.mjs';

test('user benchmark summary renders only summary and cold start, leaving raw tables and run commands to Contribute', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-summary-'));

  try {
    makeBenchmarkFixture(root, '0.1.0-alpha.2', { trial: true, reMeasured: true });
    const report = loadVersionReport(root, '0.1.0-alpha.2');

    const summary = renderSummaryMarkdown(report, { includeHeading: false });
    const summaryEmpty = renderSummaryEmptyMarkdown({ includeHeading: false });

    assert.match(summary, /## Summary/);
    assert.match(summary, /## First call \(process cold start\)/);
    assert.match(summary, /Trial run:/);
    assert.match(summary, /Rows marked `†` were re-measured individually/);
    assert.match(summary, /\.\.\/contributing\/benchmarks\/0\.1\.0-alpha\.2\.html#noisy-rows/);
    assert.match(summary, /\.\.\/contributing\/benchmarks\/0\.1\.0-alpha\.2\.html/);
    assert.doesNotMatch(summary, /## Detailed tables|## Environment|tooling\/benchmarks\/run-all\.sh|--job short/);

    assert.match(summaryEmpty, /\.\.\/contributing\/benchmarks\//);
    assert.doesNotMatch(summaryEmpty, /tooling\/benchmarks\/run-all\.sh|docs\/benchmarks\/results/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('buildBenchmarkRedirectPaths emits redirect stubs pointing at Contribute per-version pages', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-redirect-paths-'));

  try {
    makeBenchmarkFixture(root, '0.1.0-alpha.1');
    makeBenchmarkFixture(root, '0.1.0-alpha.2');

    const redirects = buildBenchmarkRedirectPaths(root);
    assert.deepEqual(
      redirects.map((entry) => entry.params.version),
      ['0.1.0-alpha.2', '0.1.0-alpha.1'],
    );
    assert.match(redirects[0].content, /redirectToPage\("\.\.\/contributing\/benchmarks\/0\.1\.0-alpha\.2\.html"\)/);
    assert.match(
      redirects[0].content,
      /\[Contribute: Benchmarks — 0\.1\.0-alpha\.2\]\(\.\.\/contributing\/benchmarks\/0\.1\.0-alpha\.2\.html\)/,
    );
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
