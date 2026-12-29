// Discovers version folders under `docs/benchmarks/results/<version>/`, orders versions newest-first
// (keeping `-trial` below the corresponding official version), parses BenchmarkDotNet CSVs and
// environment files, and validates result folders for `npm run check`.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

export const RESULTS_DIR = 'benchmarks/results';

export const SUITE_DEFINITIONS = [
  { key: 'postgresql', title: 'PostgreSQL, client and server on one machine' },
  { key: 'postgresql-delay', title: 'PostgreSQL, 1 ms per round trip' },
  { key: 'sqlite', title: 'SQLite, in memory' },
];

const STANDARD_BDN_COLUMNS = new Set([
  'Method',
  'Job',
  'Runtime',
  'Toolchain',
  'IterationCount',
  'IterationTime',
  'LaunchCount',
  'RunStrategy',
  'UnrollFactor',
  'WarmupCount',
  'InvocationCount',
  'Mean',
  'Error',
  'StdDev',
  'Median',
  'Min',
  'Max',
  'Q1',
  'Q3',
  'Ratio',
  'RatioSD',
  'Gen0',
  'Gen1',
  'Gen2',
  'Allocated',
  'Alloc Ratio',
]);

/** Lists version directory names under `docs/benchmarks/results/`, sorted newest-first. */
export function listVersions(docsDir) {
  const dir = join(docsDir, RESULTS_DIR);

  if (!existsSync(dir)) {
    return [];
  }

  return readdirSync(dir)
    .filter((entry) => !entry.startsWith('.') && statSync(join(dir, entry)).isDirectory())
    .sort((left, right) => compareVersionsDesc(left, right));
}

/**
 * Compares two version strings newest-first (SemVer-aware).
 * A `-trial` suffix sorts below the corresponding official version (for example, `0.1.0-alpha.2`
 * precedes `0.1.0-alpha.2-trial`).
 */
export function compareVersionsDesc(a, b) {
  const pa = parseVersion(a);
  const pb = parseVersion(b);

  if (pa && pb) {
    if (pa.major !== pb.major) return pb.major - pa.major;
    if (pa.minor !== pb.minor) return pb.minor - pa.minor;
    if (pa.patch !== pb.patch) return pb.patch - pa.patch;
    if (pa.pre.length === 0 && pb.pre.length > 0) return -1;
    if (pa.pre.length > 0 && pb.pre.length === 0) return 1;

    const length = Math.max(pa.pre.length, pb.pre.length);

    for (let i = 0; i < length; i++) {
      if (i >= pa.pre.length) return 1;
      if (i >= pb.pre.length) return -1;

      const left = pa.pre[i];
      const right = pb.pre[i];

      if (left !== right) {
        if (typeof left === 'number' && typeof right === 'number') return right - left;
        if (typeof left === 'number') return 1;
        if (typeof right === 'number') return -1;

        return right.localeCompare(left);
      }
    }

    if (pa.isTrial !== pb.isTrial) {
      return pa.isTrial ? 1 : -1;
    }

    return 0;
  }

  return b.localeCompare(a, undefined, { numeric: true });
}

/** Picks the newest non-trial version when available, falling back to the newest trial otherwise. */
export function selectLatestVersion(versions, isTrialLookup) {
  if (versions.length === 0) {
    return null;
  }

  const official = versions.find((version) => !isTrialLookup(version));

  return official ?? versions[0];
}

function parseVersion(text) {
  const isTrial = /-trial$/i.test(text);
  const base = isTrial ? text.slice(0, -'-trial'.length) : text;
  const match = /^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$/.exec(base);

  if (!match) {
    return null;
  }

  const pre = match[4]
    ? match[4].split('.').map((part) => (/^\d+$/.test(part) ? Number(part) : part))
    : [];

  return {
    major: Number(match[1]),
    minor: Number(match[2]),
    patch: Number(match[3]),
    pre,
    isTrial,
  };
}

/** Parses RFC-4180 CSV into `{ headers, rows }`, stripping BOM and normalizing CRLF. */
export function parseCsvTable(text) {
  const clean = text.replace(/^\uFEFF/, '').replaceAll('\r\n', '\n').replaceAll('\r', '\n');
  const rawRows = [];
  let row = [];
  let field = '';
  let inQuotes = false;

  for (let i = 0; i < clean.length; i++) {
    const ch = clean[i];

    if (inQuotes) {
      if (ch === '"' && clean[i + 1] === '"') {
        field += '"';
        i++;
      } else if (ch === '"') {
        inQuotes = false;
      } else {
        field += ch;
      }
    } else if (ch === '"') {
      inQuotes = true;
    } else if (ch === ',') {
      row.push(field);
      field = '';
    } else if (ch === '\n') {
      row.push(field);
      field = '';

      if (row.some((cell) => cell !== '')) {
        rawRows.push(row);
      }

      row = [];
    } else {
      field += ch;
    }
  }

  if (field !== '' || row.length > 0) {
    row.push(field);

    if (row.some((cell) => cell !== '')) {
      rawRows.push(row);
    }
  }

  if (rawRows.length === 0) {
    return { headers: [], rows: [] };
  }

  const headers = rawRows[0].map((header) => header.trim());

  const rows = rawRows.slice(1).map((values) => {
    const entry = {};

    for (let i = 0; i < headers.length; i++) {
      entry[headers[i]] = (values[i] ?? '').trim();
    }

    return entry;
  });

  return { headers, rows };
}

/** Parses RFC-4180 CSV into an array of row objects keyed by header name. */
export function parseCsv(text) {
  return parseCsvTable(text).rows;
}

export function parseNumber(raw) {
  if (!raw || raw === 'NA' || raw === '-') {
    return null;
  }

  const cleaned = raw.replaceAll(',', '').trim();
  const value = Number(cleaned);

  return Number.isFinite(value) ? value : null;
}

function parameterColumnsOf(headers) {
  return headers.filter(
    (header) => header && !STANDARD_BDN_COLUMNS.has(header) && !/\s\[[^\]]+\]$/.test(header),
  );
}

function formatParameterKey(line, parameterColumns) {
  if (parameterColumns.length === 0) {
    return { name: '', value: '' };
  }

  if (parameterColumns.length === 1) {
    const name = parameterColumns[0];

    return { name, value: line[name] ?? '' };
  }

  const parts = parameterColumns
    .map((name) => `${name}=${line[name] ?? ''}`)
    .filter((entry) => !entry.endsWith('='));

  return { name: '', value: parts.join(', ') };
}

function parseEnvironment(filePath) {
  const fields = {};
  const packages = [];

  for (const rawLine of readFileSync(filePath, 'utf8').replaceAll('\r\n', '\n').split('\n')) {
    const line = rawLine.trim();

    if (!line) {
      continue;
    }

    const colon = line.indexOf(':');

    if (colon === -1) {
      continue;
    }

    const key = line.slice(0, colon).trim();
    const value = line.slice(colon + 1).trim();

    if (key.startsWith('package ')) {
      packages.push({ name: key.slice('package '.length), version: value });
    } else {
      fields[key] = value;
    }
  }

  return { fields, packages };
}

function readSuiteRun(folder, errors) {
  const rows = new Map();

  if (!existsSync(folder)) {
    return rows;
  }

  for (const file of readdirSync(folder).filter((name) => name.endsWith('-report.csv')).sort()) {
    const operation = file.slice(0, -'-report.csv'.length).split('.').at(-1);
    const fullPath = join(folder, file);
    const { headers, rows: parsedRows } = parseCsvTable(readFileSync(fullPath, 'utf8'));
    const parameterColumns = parameterColumnsOf(headers);

    for (const line of parsedRows) {
      const method = line.Method;
      const mean = parseNumber(line['Mean [ns]']);

      if (!method) {
        continue;
      }

      if (mean === null) {
        errors.push({ file: fullPath, message: `${file}: ${method} has no valid Mean [ns]` });
        continue;
      }

      const error = parseNumber(line['Error [ns]']) ?? 0;
      const allocated = parseNumber(line['Allocated [B]']) ?? 0;
      const param = formatParameterKey(line, parameterColumns);
      const key = `${operation}\0${param.name}\0${param.value}\0${method}`;

      rows.set(key, {
        operation,
        parameterName: param.name,
        parameterValue: param.value,
        method,
        mean,
        error,
        allocated,
      });
    }
  }

  return rows;
}

function listRunDirs(versionDir) {
  return readdirSync(versionDir)
    .filter((entry) => /^run-\d+$/.test(entry) && statSync(join(versionDir, entry)).isDirectory())
    .sort((a, b) => Number(a.slice(4)) - Number(b.slice(4)));
}

function readFirstCall(versionDir, runDirs, errors) {
  const entries = [];

  for (const dir of runDirs) {
    const file = join(versionDir, dir, 'first-call.csv');

    if (!existsSync(file)) {
      continue;
    }

    for (const line of parseCsv(readFileSync(file, 'utf8'))) {
      const library = line.Library;
      const ms = parseNumber(line.Milliseconds);
      const workingSet = parseNumber(line.WorkingSet);
      const peak = parseNumber(line.PeakWorkingSet);

      if (!library || ms === null) {
        errors.push({ file, message: `${file}: malformed first-call row` });
        continue;
      }

      entries.push({ library, ms, workingSet, peak });
    }
  }

  return entries;
}

function readStatements(versionDir) {
  const file = join(versionDir, 'statements.csv');

  if (!existsSync(file)) {
    return [];
  }

  return parseCsv(readFileSync(file, 'utf8')).map((row) => ({
    operation: row.Operation,
    method: row.Method,
    parameter: row.Parameter ?? '',
    statements: Number(row.Statements ?? 0),
    roundTrips: Number(row.RoundTrips ?? 0),
    resets: Number(row.Resets ?? 0),
    preparedInWarmUp: Number(row.PreparedInWarmUp ?? 0),
    prepared: Number(row.Prepared ?? 0),
  }));
}

function readPing(versionDir, runDirs) {
  const entries = [];

  for (const dir of runDirs) {
    const file = join(versionDir, dir, 'ping.txt');

    if (existsSync(file)) {
      entries.push({
        run: dir,
        lines: readFileSync(file, 'utf8').replaceAll('\r\n', '\n').trim().split('\n'),
      });
    }
  }

  return entries;
}

/** Reads raw files for one version directory under `docs/benchmarks/results/<version>/`. */
export function readRawVersion(docsDir, version) {
  const versionDir = join(docsDir, RESULTS_DIR, version);
  const relativeDir = `docs/${RESULTS_DIR}/${version}`;
  const errors = [];

  const envFile = join(versionDir, 'environment.txt');
  let environment = { fields: {}, packages: [] };

  if (!existsSync(envFile)) {
    errors.push({
      file: `${relativeDir}/environment.txt`,
      message: `${relativeDir}: missing environment.txt`,
    });
  } else {
    environment = parseEnvironment(envFile);
  }

  const pgVersionFile = join(versionDir, 'postgresql-version.txt');
  const postgresqlVersion = existsSync(pgVersionFile)
    ? readFileSync(pgVersionFile, 'utf8').trim()
    : '';

  const uptimeFile = join(versionDir, 'uptime.txt');
  const uptime = existsSync(uptimeFile)
    ? readFileSync(uptimeFile, 'utf8').replaceAll('\r\n', '\n').trim().split('\n').filter(Boolean)
    : [];

  const runDirs = listRunDirs(versionDir);

  const suites = SUITE_DEFINITIONS.map((meta) => ({
    ...meta,
    runs: runDirs
      .map((dir) => join(versionDir, dir, meta.key))
      .filter((dir) => existsSync(dir))
      .map((dir) => readSuiteRun(dir, errors)),
    repeated: runDirs
      .map((dir) => join(versionDir, dir, `${meta.key}-again`))
      .filter((dir) => existsSync(dir))
      .map((dir) => readSuiteRun(dir, errors)),
  }));

  if (!suites.some((suite) => suite.runs.length > 0)) {
    errors.push({
      file: relativeDir,
      message: `${relativeDir}: no run-*/{postgresql,postgresql-delay,sqlite} BenchmarkDotNet CSV reports found`,
    });
  }

  const isTrial = environment.fields.trial === 'true' || /-trial$/i.test(version);
  const isGitHubRunner = environment.fields.runner === 'github-actions';

  return {
    version,
    environment,
    postgresqlVersion,
    uptime,
    suites,
    firstCallEntries: readFirstCall(versionDir, runDirs, errors),
    statements: readStatements(versionDir),
    ping: readPing(versionDir, runDirs),
    isTrial,
    isGitHubRunner,
    errors,
  };
}

/** Validates every version directory under `docs/benchmarks/results/`. */
export function checkBenchmarks(docsDir) {
  const versions = listVersions(docsDir);
  const errors = [];
  const loaded = [];

  for (const version of versions) {
    const raw = readRawVersion(docsDir, version);
    loaded.push(raw);
    errors.push(...raw.errors);
  }

  return { versions, loaded, errors };
}
