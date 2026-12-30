import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import {
  checkBenchmarks,
  compareVersionsDesc,
  discoverVersions,
  listVersions,
  parseCsv,
  readRawVersion,
  selectLatestVersion,
} from './reader.mjs';
import { renderMarkdownToHtml, renderVersionMarkdown } from './render.mjs';
import { compareRows, summarizeVersion, validateVersionReport } from './summary.mjs';

// Full header matching BenchmarkDotNet 0.14.0 CsvExporter output with MemoryDiagnoser and Median column.
const REAL_BDN_HEADER = [
  'Method',
  'Job',
  'AnalyzeLaunchVariance',
  'EvaluateOverhead',
  'MaxAbsoluteError',
  'MaxRelativeError',
  'MinInvokeCount',
  'MinIterationTime',
  'OutlierMode',
  'Affinity',
  'EnvironmentVariables',
  'Jit',
  'LargeAddressAware',
  'Platform',
  'PowerPlanMode',
  'Runtime',
  'AllowVeryLargeObjects',
  'Concurrent',
  'CpuGroups',
  'Force',
  'HeapAffinitizeMask',
  'HeapCount',
  'NoAffinitize',
  'RetainVm',
  'Server',
  'Arguments',
  'BuildConfiguration',
  'Clock',
  'EngineFactory',
  'NuGetReferences',
  'Toolchain',
  'IsMutator',
  'InvocationCount',
  'IterationCount',
  'IterationTime',
  'LaunchCount',
  'MaxIterationCount',
  'MaxWarmupIterationCount',
  'MemoryRandomization',
  'MinIterationCount',
  'MinWarmupIterationCount',
  'RunStrategy',
  'UnrollFactor',
  'WarmupCount',
];

const REAL_BDN_JOB_DEFAULTS = [
  'Dry',
  'False',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  '1',
  '1',
  'Default',
  '1',
  'Default',
  'Default',
  'Default',
  'Default',
  'Default',
  'ColdStart',
  '1',
  '0',
];

function makeRealBdnCsv(extraParamColumns, rows) {
  const header = [
    ...REAL_BDN_HEADER,
    ...extraParamColumns,
    'Mean [ns]',
    'Error [ns]',
    'StdDev [ns]',
    'Median [ns]',
    'Ratio',
    'Gen0',
    'Allocated [B]',
    'Alloc Ratio',
  ];

  const lines = [header.join(',')];

  for (const row of rows) {
    lines.push(
      [
        row.method,
        ...REAL_BDN_JOB_DEFAULTS,
        ...(row.params ?? []),
        row.mean,
        row.error ?? 100,
        row.stdDev ?? 50,
        row.mean,
        row.ratio ?? '1.00',
        '0.0100',
        row.allocated ?? 1024,
        '1.00',
      ].join(','),
    );
  }

  return lines.join('\n');
}

function makeFixture(root, version, { meanGoodb, meanDapper, meanEf, meanNh, trial = false } = {}) {
  const dir = join(root, 'benchmarks/results', version);
  const pg1 = join(dir, 'run-1/postgresql');
  const pg2 = join(dir, 'run-2/postgresql');
  const sq1 = join(dir, 'run-1/sqlite');

  mkdirSync(pg1, { recursive: true });
  mkdirSync(pg2, { recursive: true });
  mkdirSync(sq1, { recursive: true });

  writeFileSync(
    join(dir, 'environment.txt'),
    [
      `version: ${version}`,
      'commit: deadbeef',
      'date: 2026-12-29',
      ...(trial ? ['trial: true'] : []),
      'architecture: x86_64',
      'cores: 8',
      'memory: 16.0 GiB',
      'operating system: Ubuntu 24.04',
      'dotnet sdk: 11.0.101',
      'package Dapper.AOT: 1.1.0',
      'package NHibernate: 5.7.1',
    ].join('\n'),
  );

  writeFileSync(join(dir, 'postgresql-version.txt'), 'PostgreSQL 17.2\n');

  const pgCsv = (scale) =>
    makeRealBdnCsv([], [
      { method: 'Goodb', mean: meanGoodb * scale, error: 500, allocated: 2048 },
      { method: 'DapperAot', mean: meanDapper * scale, error: 500, allocated: 1024 },
      { method: 'EfCore', mean: (meanEf + 50000) * scale, error: 1000, allocated: 8192 },
      { method: 'EfCoreCompiled', mean: meanEf * scale, error: 1000, allocated: 4096 },
      { method: 'NHibernate', mean: (meanNh + 20000) * scale, error: 1000, allocated: 16384 },
      { method: 'NHibernateStateless', mean: meanNh * scale, error: 1000, allocated: 12288 },
    ]);

  writeFileSync(join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'), pgCsv(1.0));
  writeFileSync(join(pg2, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'), pgCsv(1.02));

  writeFileSync(
    join(sq1, 'Goodb.Benchmarks.Benchmarks.ReadByKeyBenchmarks-report.csv'),
    makeRealBdnCsv([], [
      { method: 'Goodb', mean: 10000, error: 100, allocated: 1024 },
      { method: 'DapperAot', mean: 10050, error: 100, allocated: 1024 },
    ]),
  );

  writeFileSync(
    join(sq1, 'Goodb.Benchmarks.Benchmarks.LoggedReadByKeyBenchmarks-report.csv'),
    makeRealBdnCsv([], [
      { method: 'WithoutOptions', mean: 10000, error: 100, allocated: 1024 },
      { method: 'DebugOff', mean: 15000, error: 100, allocated: 1024 },
    ]),
  );

  writeFileSync(
    join(dir, 'run-1/first-call.csv'),
    [
      'Library,Round,Milliseconds,WorkingSet,PeakWorkingSet',
      'Goodb,1,45.2,30000000,32000000',
      'Goodb (Native AOT),1,12.4,10000000,11000000',
      'Dapper.AOT,1,50.1,32000000,34000000',
      'EF Core,1,45.2,40000000,42000000',
    ].join('\n'),
  );

  writeFileSync(
    join(dir, 'statements.csv'),
    [
      'Operation,Method,Parameter,Statements,RoundTrips,Resets,PreparedInWarmUp,Prepared',
      'ReadByKey,Goodb,,1,1,0,1,0',
      'ReadNested,Goodb,Parents=20,2,2,0,2,0',
    ].join('\n'),
  );
}

test('compareVersionsDesc orders semver newest first and places -trial below its official version', () => {
  const input = [
    '0.1.0-alpha.2-trial',
    '0.1.0-alpha.2',
    '0.1.0-alpha.10',
    '0.1.0-trial',
    '0.1.0',
    '0.2.0-beta.1',
    '0.1.0-alpha.1',
  ];

  const sorted = [...input].sort(compareVersionsDesc);

  assert.deepEqual(sorted, [
    '0.2.0-beta.1',
    '0.1.0',
    '0.1.0-trial',
    '0.1.0-alpha.10',
    '0.1.0-alpha.2',
    '0.1.0-alpha.2-trial',
    '0.1.0-alpha.1',
  ]);
});

test('selectLatestVersion prefers newest non-trial version when both exist', () => {
  const versions = ['0.1.0-alpha.3-trial', '0.1.0-alpha.2', '0.1.0-alpha.1'];
  const latest = selectLatestVersion(versions, (v) => v.endsWith('-trial'));

  assert.equal(latest, '0.1.0-alpha.2');
});

test('discoverVersions picks newest non-trial version from environment.txt without parsing historical CSVs', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-discover-'));

  try {
    makeFixture(root, '0.1.0-alpha.2', { meanGoodb: 100000, meanDapper: 90000, meanEf: 180000, meanNh: 250000 });
    const trialDir = join(root, 'benchmarks/results/0.1.0-alpha.3');
    mkdirSync(trialDir, { recursive: true });
    writeFileSync(join(trialDir, 'environment.txt'), 'version: 0.1.0-alpha.3\ntrial: true\n');

    const { versions, latestVersion } = discoverVersions(root);

    assert.deepEqual(versions, ['0.1.0-alpha.3', '0.1.0-alpha.2']);
    assert.equal(latestVersion, '0.1.0-alpha.2');
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('parseCsv handles quoted fields and BOM', () => {
  const rows = parseCsv('\uFEFFMethod,Mean [ns]\r\nGoodb,"1,234.5"\r\n');

  assert.deepEqual(rows, [{ Method: 'Goodb', 'Mean [ns]': '1,234.5' }]);
});

test('compareRows returns structured verdict, ratio, and winner without Markdown', () => {
  const baseline = { value: 100, low: 95, high: 105 };

  const baselineWin = compareRows(baseline, { value: 200, low: 190, high: 210 }, 'EF Core');
  assert.equal(baselineWin.verdict, 'baseline');
  assert.equal(baselineWin.winner, 'Goodb');
  assert.equal(baselineWin.ratio, 2);

  const peerWin = compareRows(baseline, { value: 50, low: 45, high: 55 }, 'Dapper.AOT');
  assert.equal(peerWin.verdict, 'peer');
  assert.equal(peerWin.winner, 'Dapper.AOT');
  assert.equal(peerWin.ratio, 2);

  const level = compareRows(baseline, { value: 108, low: 100, high: 116 }, 'NHibernate');
  assert.equal(level.verdict, 'level');
  assert.equal(level.winner, null);

  const customBaseline = compareRows(baseline, { value: 150, low: 145, high: 155 }, 'DebugOff', 'WithoutOptions');
  assert.equal(customBaseline.verdict, 'baseline');
  assert.equal(customBaseline.winner, 'WithoutOptions');
  assert.equal(customBaseline.ratio, 1.5);
});

test('reads multiple versions with full BenchmarkDotNet headers, renders wins, losses, level, trial notice, and links', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-docs-'));

  try {
    makeFixture(root, '0.1.0-alpha.1', { meanGoodb: 100000, meanDapper: 80000, meanEf: 180000, meanNh: 250000 });
    makeFixture(root, '0.1.0-alpha.2-trial', {
      meanGoodb: 100000,
      meanDapper: 80000,
      meanEf: 180000,
      meanNh: 250000,
      trial: true,
    });

    const versions = listVersions(root);
    assert.deepEqual(versions, ['0.1.0-alpha.2-trial', '0.1.0-alpha.1']);

    const check = checkBenchmarks(root);
    assert.equal(check.errors.length, 0);

    for (const raw of check.loaded) {
      assert.equal(validateVersionReport(raw).length, 0);
    }

    const latest = summarizeVersion(readRawVersion(root, versions[0]));
    assert.equal(latest.suites[0].summaryRows[0].label, 'One row by key');
    assert.equal(latest.statements[1].label, 'Posts with 10 comments (20 parents)');
    assert.equal(latest.firstCall.find((r) => r.library === 'EF Core').comparison.verdict, 'level');

    const markdown = renderVersionMarkdown(latest, versions, { isLatest: true, latestVersion: versions[0] });

    assert.doesNotMatch(markdown, /AnalyzeLaunchVariance/);
    assert.match(markdown, /\| One row by key \|/);
    assert.match(markdown, /\| Prepared \(warm-up\) \| Prepared \(call\) \|/);
    assert.match(markdown, /\| One row by key \| Goodb \| 1 \| 1 \| 0 \| 1 \| 0 \|/);
    assert.match(markdown, /\| EF Core \| 45\.2 ms \| .* \| \*level\* \|/);
    assert.match(markdown, /Dapper\.AOT 1\.25× faster/);
    assert.match(markdown, /\*\*Goodb 1\.80× faster\*\*/);
    assert.match(markdown, /\*\*Goodb 2\.50× faster\*\*/);
    assert.match(markdown, /\*level\*/);
    assert.match(markdown, /× WithoutOptions/);
    assert.match(markdown, /\*\*WithoutOptions 1\.50× faster\*\*/);
    assert.match(markdown, /Trial run:/);
    assert.match(markdown, /GitHub Actions runners and other shared machines are noisy/);
    assert.match(markdown, /\[0\.1\.0-alpha\.1\]\(\.\/0\.1\.0-alpha\.1\.html\)/);

    const html = renderMarkdownToHtml(markdown);
    assert.match(html, /<h2 id="summary">Summary<\/h2>/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('parses single Parents, non-Parents, and multi-parameter BenchmarkDotNet CSVs without leaking metadata or parents suffix', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-params-'));

  try {
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    const pg1 = join(dir, 'run-1/postgresql');
    mkdirSync(pg1, { recursive: true });
    writeFileSync(join(dir, 'environment.txt'), 'version: 0.1.0-alpha.2\ncommit: abc\ndate: 2026-12-29\n');

    writeFileSync(
      join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.ReadNested-report.csv'),
      makeRealBdnCsv(
        ['Parents'],
        [
          { method: 'Goodb', params: ['1'], mean: 50000 },
          { method: 'DapperAot', params: ['1'], mean: 60000 },
          { method: 'Goodb', params: ['20'], mean: 150000 },
          { method: 'DapperAot', params: ['20'], mean: 180000 },
        ],
      ),
    );

    writeFileSync(
      join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.InsertManyRows-report.csv'),
      makeRealBdnCsv(
        ['Rows'],
        [
          { method: 'Goodb', params: ['10'], mean: 50000 },
          { method: 'DapperAot', params: ['10'], mean: 60000 },
        ],
      ),
    );

    writeFileSync(
      join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.CustomMatrix-report.csv'),
      makeRealBdnCsv(
        ['Batch', 'Threads'],
        [
          { method: 'Goodb', params: ['10', '4'], mean: 50000 },
          { method: 'DapperAot', params: ['10', '4'], mean: 60000 },
        ],
      ),
    );

    const report = summarizeVersion(readRawVersion(root, '0.1.0-alpha.2'));
    const labels = report.suites[0].summaryRows.map((row) => row.label);

    assert.deepEqual(labels, [
      'Posts with 10 comments (1 parent)',
      'Posts with 10 comments (20 parents)',
      'Insert 100 rows (Rows=10)',
      'CustomMatrix (Batch=10, Threads=4)',
    ]);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('empty run directories fail checkBenchmarks and do not emit empty suite sections', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-empty-run-'));

  try {
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    mkdirSync(join(dir, 'run-1/sqlite'), { recursive: true });
    writeFileSync(join(dir, 'environment.txt'), 'version: 0.1.0-alpha.2\ncommit: abc\ndate: 2026-12-29\n');

    const check = checkBenchmarks(root);
    assert.equal(check.errors.length, 1);

    const report = summarizeVersion(check.loaded[0]);
    assert.equal(report.suites.length, 0);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('validateVersionReport fails when a comparative peer method is not mapped in METHOD_TO_LIBRARY', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-unmapped-'));

  try {
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    const pg1 = join(dir, 'run-1/postgresql');
    mkdirSync(pg1, { recursive: true });
    writeFileSync(join(dir, 'environment.txt'), 'version: 0.1.0-alpha.2\ncommit: abc\ndate: 2026-12-29\n');
    writeFileSync(
      join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'),
      makeRealBdnCsv([], [
        { method: 'Goodb', mean: 10000 },
        { method: 'UnknownPeer', mean: 12000 },
      ]),
    );

    const raw = readRawVersion(root, '0.1.0-alpha.2');
    const validationErrors = validateVersionReport(raw);

    assert.equal(validationErrors.length, 1);
    assert.match(validationErrors[0].message, /UnknownPeer/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('single-round re-measurement reports dash spread and zero first-call medians do not divide by zero', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-again-'));

  try {
    makeFixture(root, '0.1.0-alpha.2', { meanGoodb: 100000, meanDapper: 90000, meanEf: 180000, meanNh: 250000 });
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    const againDir = join(dir, 'run-1/postgresql-again');
    mkdirSync(againDir, { recursive: true });
    writeFileSync(
      join(againDir, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'),
      makeRealBdnCsv([], [
        { method: 'Goodb', mean: 98000, error: 400, allocated: 2048 },
        { method: 'DapperAot', mean: 88000, error: 400, allocated: 1024 },
      ]),
    );
    writeFileSync(
      join(dir, 'run-1/first-call.csv'),
      [
        'Library,Round,Milliseconds,WorkingSet,PeakWorkingSet',
        'Goodb,1,45.2,30000000,32000000',
        'Dapper.AOT,1,0,32000000,34000000',
      ].join('\n'),
    );

    const report = summarizeVersion(readRawVersion(root, '0.1.0-alpha.2'));
    const pgSuite = report.suites.find((s) => s.key === 'postgresql');
    const goodbDetail = pgSuite.detailGroups[0].rows.find((r) => r.method === 'Goodb');
    const noisyEntry = report.noisy.find((n) => n.method === 'Goodb');
    const dapperFirstCall = report.firstCall.find((r) => r.library === 'Dapper.AOT');
    const markdown = renderVersionMarkdown(report, ['0.1.0-alpha.2'], { isLatest: true });

    assert.equal(goodbDetail.spread, '—');
    assert.equal(noisyEntry.finalSpread, '—');
    assert.equal(dapperFirstCall.comparison.verdict, 'level');
    assert.equal(Number.isFinite(dapperFirstCall.comparison.ratio), true);
    assert.match(markdown, /Rows marked `†` were re-measured individually/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('first-call compares per-round medians robustly against single-process outliers', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-firstcall-rounds-'));

  try {
    makeFixture(root, '0.1.0-alpha.2', { meanGoodb: 100000, meanDapper: 90000, meanEf: 180000, meanNh: 250000 });
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    // Goodb has a single 200ms outlier inside run-1, but its per-round medians are 40ms and 42ms,
    // well below EF Core's per-round medians of 100ms and 105ms; Dapper.AOT overlaps (41ms and 44ms).
    writeFileSync(
      join(dir, 'run-1/first-call.csv'),
      [
        'Library,Round,Milliseconds,WorkingSet,PeakWorkingSet',
        'Goodb,1,39,30000000,32000000',
        'Goodb,2,40,30000000,32000000',
        'Goodb,3,200,30000000,32000000',
        'Dapper.AOT,1,41,30000000,32000000',
        'EF Core,1,100,40000000,42000000',
      ].join('\n'),
    );
    writeFileSync(
      join(dir, 'run-2/first-call.csv'),
      [
        'Library,Round,Milliseconds,WorkingSet,PeakWorkingSet',
        'Goodb,1,42,30000000,32000000',
        'Dapper.AOT,1,44,30000000,32000000',
        'EF Core,1,105,40000000,42000000',
      ].join('\n'),
    );

    const report = summarizeVersion(readRawVersion(root, '0.1.0-alpha.2'));
    assert.equal(report.firstCall.find((r) => r.library === 'EF Core').comparison.verdict, 'baseline');
    assert.equal(report.firstCall.find((r) => r.library === 'Dapper.AOT').comparison.verdict, 'level');
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('first-call compares a Native AOT row with Goodb Native AOT and a JIT row with Goodb on the JIT', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-firstcall-aot-'));

  try {
    makeFixture(root, '0.1.0-alpha.2', { meanGoodb: 100000, meanDapper: 90000, meanEf: 180000, meanNh: 250000 });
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

    const report = summarizeVersion(readRawVersion(root, '0.1.0-alpha.2'));
    const comparisonOf = (library) => report.firstCall.find((r) => r.library === library).comparison;

    assert.equal(comparisonOf('Dapper.AOT').baselineName, 'Goodb');
    assert.equal(comparisonOf('Dapper.AOT').ratio, 1.5);
    assert.equal(comparisonOf('Dapper.AOT (Native AOT)').baselineName, 'Goodb (Native AOT)');
    assert.equal(comparisonOf('Dapper.AOT (Native AOT)').winner, 'Goodb (Native AOT)');
    assert.equal(comparisonOf('Dapper.AOT (Native AOT)').ratio, 1.5);
    assert.equal(comparisonOf('Goodb (Native AOT)').baselineName, 'Goodb');
    assert.equal(comparisonOf('Goodb (Native AOT)').ratio, 5);

    const markdown = renderVersionMarkdown(report, ['0.1.0-alpha.2'], { isLatest: true });

    assert.match(markdown, /\*\*Goodb \(Native AOT\) 1\.50× faster\*\*/);
    assert.match(markdown, /A Native AOT row is compared with Goodb \(Native AOT\)/);
    assert.match(markdown, /it uses no compiled model\./);
    assert.match(markdown, /EF Core and NHibernate have no Native AOT row:/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test('listVersions returns empty array when results directory does not exist', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-empty-'));

  try {
    assert.deepEqual(listVersions(root), []);
    assert.equal(checkBenchmarks(root).errors.length, 0);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
