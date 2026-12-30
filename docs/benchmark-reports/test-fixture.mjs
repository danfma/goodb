// Test fixture helpers producing realistic BenchmarkDotNet 0.14.0 CSV outputs and version trees.
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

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

export function makeRealBdnCsv(extraParamColumns, rows) {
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

export function makeBenchmarkFixture(
  root,
  version,
  { meanGoodb = 100000, meanDapper = 90000, meanEf = 180000, meanNh = 250000, trial = false, reMeasured = false } = {},
) {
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

  if (reMeasured) {
    const againDir = join(dir, 'run-1/postgresql-again');
    mkdirSync(againDir, { recursive: true });
    writeFileSync(
      join(againDir, 'Goodb.Benchmarks.PostgreSql.Operations.ReadByKey-report.csv'),
      makeRealBdnCsv([], [
        { method: 'Goodb', mean: meanGoodb * 0.98, error: 400, allocated: 2048 },
        { method: 'DapperAot', mean: meanDapper * 0.98, error: 400, allocated: 1024 },
      ]),
    );
  }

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
