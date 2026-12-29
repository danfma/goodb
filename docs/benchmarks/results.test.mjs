import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import {
  checkBenchmarks,
  compareVersionsDesc,
  listVersions,
  parseCsv,
  readRawVersion,
  selectLatestVersion,
} from './reader.mjs';
import { renderMarkdownToHtml, renderVersionMarkdown } from './render.mjs';
import { compareRows, summarizeVersion } from './summary.mjs';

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
    [
      'Method,Mean [ns],Error [ns],Allocated [B]',
      `Goodb,${meanGoodb * scale},500,2048`,
      `DapperAot,${meanDapper * scale},500,1024`,
      `EfCore,${(meanEf + 50000) * scale},1000,8192`,
      `EfCoreCompiled,${meanEf * scale},1000,4096`,
      `NHibernate,${(meanNh + 20000) * scale},1000,16384`,
      `NHibernateStateless,${meanNh * scale},1000,12288`,
    ].join('\n');

  writeFileSync(join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'), pgCsv(1.0));
  writeFileSync(join(pg2, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'), pgCsv(1.02));

  writeFileSync(
    join(sq1, 'Goodb.Benchmarks.Benchmarks.ReadByKeyBenchmarks-report.csv'),
    [
      'Method,Mean [ns],Error [ns],Allocated [B]',
      'Goodb,10000,100,1024',
      'DapperAot,10050,100,1024',
    ].join('\n'),
  );

  writeFileSync(
    join(sq1, 'Goodb.Benchmarks.Benchmarks.LoggedReadByKeyBenchmarks-report.csv'),
    [
      'Method,Mean [ns],Error [ns],Allocated [B]',
      'WithoutOptions,10000,100,1024',
      'DebugOff,15000,100,1024',
    ].join('\n'),
  );

  writeFileSync(
    join(dir, 'run-1/first-call.csv'),
    [
      'Library,Round,Milliseconds,WorkingSet,PeakWorkingSet',
      'Goodb,1,45.2,30000000,32000000',
      'Goodb (Native AOT),1,12.4,10000000,11000000',
      'Dapper.AOT,1,50.1,32000000,34000000',
    ].join('\n'),
  );

  writeFileSync(
    join(dir, 'statements.csv'),
    [
      'Operation,Method,Parameter,Statements,RoundTrips,Resets,PreparedInWarmUp,Prepared',
      'ReadByKey,Goodb,,1,1,0,0,0',
      'ReadByKey,DapperAot,,1,1,0,0,0',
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

test('parseCsv handles quoted fields and BOM', () => {
  const rows = parseCsv('\uFEFFMethod,Mean [ns]\r\nGoodb,"1,234.5"\r\n');

  assert.deepEqual(rows, [{ Method: 'Goodb', 'Mean [ns]': '1,234.5' }]);
});

test('compareRows reports baseline win, peer win, and level inside error interval', () => {
  const baseline = { value: 100, low: 95, high: 105 };

  assert.equal(compareRows(baseline, { value: 200, low: 190, high: 210 }, 'EF Core').text, '**Goodb 2.00× faster**');
  assert.equal(compareRows(baseline, { value: 50, low: 45, high: 55 }, 'Dapper.AOT').text, 'Dapper.AOT 2.00× faster');
  assert.equal(compareRows(baseline, { value: 108, low: 100, high: 116 }, 'NHibernate').text, '*level*');
  assert.equal(
    compareRows(baseline, { value: 150, low: 145, high: 155 }, 'DebugOff', 'WithoutOptions').text,
    '**WithoutOptions 1.50× faster**',
  );
});

test('reads multiple versions, renders wins, losses, level, trial notice, dynamic baseline, and links', () => {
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

    const latest = summarizeVersion(readRawVersion(root, versions[0]));
    const markdown = renderVersionMarkdown(latest, versions, { isLatest: true, latestVersion: versions[0] });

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

test('supports arbitrary non-Parents BenchmarkDotNet parameter columns without collisions', () => {
  const root = mkdtempSync(join(tmpdir(), 'goodb-bench-params-'));

  try {
    const dir = join(root, 'benchmarks/results/0.1.0-alpha.2');
    const pg1 = join(dir, 'run-1/postgresql');
    mkdirSync(pg1, { recursive: true });
    writeFileSync(join(dir, 'environment.txt'), 'version: 0.1.0-alpha.2\ncommit: abc\ndate: 2026-12-29\n');
    writeFileSync(
      join(pg1, 'Goodb.Benchmarks.PostgreSql.Operations.InsertManyRows-report.csv'),
      [
        'Method,Rows,Mean [ns],Error [ns],Allocated [B]',
        'Goodb,10,50000,500,2048',
        'DapperAot,10,60000,500,2048',
        'Goodb,100,150000,1000,8192',
        'DapperAot,100,180000,1000,8192',
      ].join('\n'),
    );

    const report = summarizeVersion(readRawVersion(root, '0.1.0-alpha.2'));
    const labels = report.suites[0].summaryRows.map((row) => row.label);

    assert.deepEqual(labels, ['Insert 100 rows (Rows=10)', 'Insert 100 rows (Rows=100)']);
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
