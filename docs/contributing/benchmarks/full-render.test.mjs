// Tests for the Contribute full benchmark report route (`docs/contributing/benchmarks/`).
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { loadVersionReport } from '../../benchmark-reports/loader.mjs';
import { makeBenchmarkFixture } from '../../benchmark-reports/test-fixture.mjs';
import { buildFullBenchmarkPaths } from './[version].paths.mjs';
import { renderContributeEmptyMarkdown, renderFullVersionMarkdown } from './full-render.mjs';

test('full contributor report renders wins, losses, level, statements, trial notice, links, and run steps', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-full-'));

  try {
    makeBenchmarkFixture(root, '0.1.0-alpha.1', { meanGoodb: 100000, meanDapper: 80000 });
    makeBenchmarkFixture(root, '0.1.0-alpha.2-trial', {
      meanGoodb: 100000,
      meanDapper: 80000,
      trial: true,
      reMeasured: true,
    });

    const latest = loadVersionReport(root, '0.1.0-alpha.2-trial');
    const markdown = renderFullVersionMarkdown(latest, ['0.1.0-alpha.2-trial', '0.1.0-alpha.1'], {
      isLatest: true,
      latestVersion: '0.1.0-alpha.2-trial',
    });

    assert.doesNotMatch(markdown, /AnalyzeLaunchVariance/);
    assert.match(markdown, /\| One row by key † \|/);
    assert.match(markdown, /Rows marked `†` were re-measured individually/);
    assert.match(markdown, /\| Prepared \(warm-up\) \| Prepared \(call\) \|/);
    assert.match(markdown, /\| One row by key \| Goodb \| 1 \| 1 \| 0 \| 1 \| 0 \|/);
    assert.match(markdown, /\| EF Core \| 45\.2 ms \| .* \| \*level\* \|/);
    assert.match(markdown, /Dapper\.AOT 1\.25× faster/);
    assert.match(markdown, /\*\*Goodb 1\.86× faster\*\*/);
    assert.match(markdown, /\*\*Goodb 2\.58× faster\*\*/);
    assert.match(markdown, /\*level\*/);
    assert.match(markdown, /× WithoutOptions/);
    assert.match(markdown, /\*\*WithoutOptions 1\.50× faster\*\*/);
    assert.match(markdown, /Trial run:/);
    assert.match(markdown, /GitHub Actions runners and other shared machines are noisy/);
    assert.match(markdown, /\[0\.1\.0-alpha\.1\]\(\.\/0\.1\.0-alpha\.1\.html\)/);
    assert.match(markdown, /## Detailed tables/);
    assert.match(markdown, /## Running the suite/);

    const empty = renderContributeEmptyMarkdown({ includeHeading: false });
    assert.match(empty, /## Running the suite/);
    assert.match(empty, /tooling\/benchmarks\/run-all\.sh/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('full report renders Native AOT first-call comparison notes and baseline text', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-full-aot-'));

  try {
    makeBenchmarkFixture(root, '0.1.0-alpha.2');
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    const csv = [
      'Library,Round,Milliseconds,WorkingSet,PeakWorkingSet',
      'Goodb,1,100,30000000,32000000',
      'Dapper.AOT,1,150,30000000,32000000',
      'Goodb (Native AOT),1,20,10000000,11000000',
      'Dapper.AOT (Native AOT),1,30,10000000,11000000',
    ].join('\n');
    writeFileSync(join(dir, 'run-1/first-call.csv'), csv);
    writeFileSync(join(dir, 'run-2/first-call.csv'), csv);

    const report = loadVersionReport(root, '0.1.0-alpha.2');
    const markdown = renderFullVersionMarkdown(report, ['0.1.0-alpha.2'], { isLatest: true });

    assert.match(markdown, /\*\*Goodb \(Native AOT\) 1\.50× faster\*\*/);
    assert.match(markdown, /A Native AOT row is compared with Goodb \(Native AOT\)/);
    assert.match(markdown, /it uses no compiled model\./);
    assert.match(markdown, /EF Core and NHibernate have no Native AOT row:/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('buildFullBenchmarkPaths emits full pages for latest and archived versions', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-full-paths-'));

  try {
    makeBenchmarkFixture(root, '0.1.0-alpha.1');
    makeBenchmarkFixture(root, '0.1.0-alpha.2');

    const fullPages = buildFullBenchmarkPaths(root);
    assert.deepEqual(
      fullPages.map((entry) => entry.params.version),
      ['0.1.0-alpha.2', '0.1.0-alpha.1'],
    );
    assert.match(fullPages[0].content, /# Benchmarks \(0\.1\.0-alpha\.2\)/);
    assert.match(fullPages[0].content, /## Detailed tables/);
    assert.match(fullPages[0].content, /## Running the suite/);
    assert.match(fullPages[1].content, /# Benchmarks — 0\.1\.0-alpha\.1/);
    assert.match(fullPages[1].content, /Viewing archived results for \*\*0\.1\.0-alpha\.1\*\*/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
