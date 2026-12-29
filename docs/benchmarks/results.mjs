// Reads stored BenchmarkDotNet CSV reports and environment metadata from `docs/benchmarks/results/<version>/`,
// aggregates multiple runs, compares Goodb against Dapper.AOT, EF Core, and NHibernate, and builds the data and
// Markdown pages for the documentation site at VitePress build time.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

export const RESULTS_DIR = 'benchmarks/results';

const SUITES = [
  { key: 'postgresql', title: 'PostgreSQL, client and server on one machine' },
  { key: 'postgresql-delay', title: 'PostgreSQL, 1 ms per round trip' },
  { key: 'sqlite', title: 'SQLite, in memory' },
];

const PEERS = ['Dapper.AOT', 'EF Core', 'NHibernate'];

const METHOD_TO_LIBRARY = new Map([
  ['DapperAot', 'Dapper.AOT'],
  ['DapperAotPerLevel', 'Dapper.AOT'],
  ['DapperAotOneCommand', 'Dapper.AOT'],
  ['EfCore', 'EF Core'],
  ['EfCoreSplit', 'EF Core'],
  ['EfCoreCompiled', 'EF Core'],
  ['NHibernate', 'NHibernate'],
  ['NHibernateStateless', 'NHibernate'],
]);

const OPERATION_LABELS = new Map([
  // PostgreSQL
  ['ReadByKey', 'One row by key'],
  ['ReadManyRows', 'One hundred rows'],
  ['ReadProjected', 'Two columns of 100 wide rows'],
  ['ReadFiltered', 'Optional filters, one page'],
  ['ReadNested', 'Posts with 10 comments'],
  ['ReadDeep', 'Three levels, two collections'],
  ['ReadTopPerParent', 'Latest 3 comments per post'],
  ['UpdateByKey', 'Update one row'],
  ['DeleteByKey', 'Delete one row'],
  ['Upsert', 'Upsert one row'],
  ['InsertParentAndChild', 'Two dependent inserts'],
  ['InsertParentAndTwoChildren', 'Parent and two children'],
  ['InsertManyRows', 'Insert 100 rows'],
  // SQLite
  ['ReadByKeyBenchmarks', 'One row by key'],
  ['FilteredReadBenchmarks', 'Rows of a category'],
  ['InsertBenchmarks', 'Insert one row'],
  ['InsertManyRowsBenchmarks', 'Insert 100 rows'],
  ['UpdateBenchmarks', 'Update one row'],
  ['DeleteBenchmarks', 'Delete one row'],
  ['LoggedReadByKeyBenchmarks', 'Read by key with SQL logging'],
]);

const OPERATION_ORDER = [...OPERATION_LABELS.keys()];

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

/** Compares two version strings newest-first (semver-aware with lexicographical fallback). */
export function compareVersionsDesc(a, b) {
  const pa = parseSemver(a);
  const pb = parseSemver(b);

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
  }

  return b.localeCompare(a, undefined, { numeric: true });
}

function parseSemver(text) {
  const match = /^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$/.exec(text);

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
  };
}

/** Parses RFC-4180 CSV into an array of row objects keyed by header name. */
export function parseCsv(text) {
  const clean = text.replace(/^\uFEFF/, '').replaceAll('\r\n', '\n').replaceAll('\r', '\n');
  const rows = [];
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
        rows.push(row);
      }

      row = [];
    } else {
      field += ch;
    }
  }

  if (field !== '' || row.length > 0) {
    row.push(field);

    if (row.some((cell) => cell !== '')) {
      rows.push(row);
    }
  }

  if (rows.length === 0) {
    return [];
  }

  const headers = rows[0].map((header) => header.trim());

  return rows.slice(1).map((values) => {
    const entry = {};

    for (let i = 0; i < headers.length; i++) {
      entry[headers[i]] = (values[i] ?? '').trim();
    }

    return entry;
  });
}

function parseNumber(raw) {
  if (!raw || raw === 'NA' || raw === '-') {
    return null;
  }

  const cleaned = raw.replaceAll(',', '').trim();
  const value = Number(cleaned);

  return Number.isFinite(value) ? value : null;
}

function median(values) {
  const sorted = [...values].sort((a, b) => a - b);
  const mid = Math.floor(sorted.length / 2);

  return sorted.length % 2 === 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
}

function spread(means) {
  if (means.length <= 1) {
    return 0;
  }

  const med = median(means);

  return med === 0 ? 0 : (Math.max(...means) - Math.min(...means)) / med;
}

export function formatDuration(nanoseconds) {
  const units = [
    { limit: 1e3, divisor: 1, unit: 'ns' },
    { limit: 1e6, divisor: 1e3, unit: 'µs' },
    { limit: 1e9, divisor: 1e6, unit: 'ms' },
  ];

  for (const { limit, divisor, unit } of units) {
    if (nanoseconds < limit) {
      const value = nanoseconds / divisor;

      return `${value >= 100 ? value.toFixed(0) : value.toFixed(1)} ${unit}`;
    }
  }

  return `${(nanoseconds / 1e9).toFixed(2)} s`;
}

export function formatBytes(bytes) {
  if (!bytes) {
    return '—';
  }

  if (bytes < 1024) {
    return `${bytes.toFixed(0)} B`;
  }

  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`;
  }

  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export function formatPercent(ratio) {
  return `${(ratio * 100).toFixed(0)}%`;
}

/**
 * Compares Goodb (baseline) against a peer row using non-overlapping confidence intervals.
 * Two rows whose intervals overlap are reported as `level`; otherwise the faster library and ratio are named.
 */
export function compareRows(goodb, peer, peerName) {
  if (goodb.high >= peer.low && peer.high >= goodb.low) {
    return { verdict: 'level', ratio: peer.value / goodb.value, text: '*level*', plain: 'level' };
  }

  if (goodb.value < peer.value) {
    const ratio = peer.value / goodb.value;

    return {
      verdict: 'goodb',
      ratio,
      text: `**Goodb ${ratio.toFixed(2)}× faster**`,
      plain: `Goodb ${ratio.toFixed(2)}× faster`,
    };
  }

  const ratio = goodb.value / peer.value;

  return {
    verdict: 'peer',
    ratio,
    text: `${peerName} ${ratio.toFixed(2)}× faster`,
    plain: `${peerName} ${ratio.toFixed(2)}× faster`,
  };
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
    const parsed = parseCsv(readFileSync(fullPath, 'utf8'));

    for (const line of parsed) {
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
      const parameter = line.Parents ?? '';
      const key = `${operation}\0${parameter}\0${method}`;

      rows.set(key, { operation, parameter, method, mean, error, allocated });
    }
  }

  return rows;
}

function summarizeSuite(versionDir, suiteKey, errors) {
  const runDirs = readdirSync(versionDir)
    .filter((entry) => /^run-\d+$/.test(entry) && statSync(join(versionDir, entry)).isDirectory())
    .sort((a, b) => Number(a.slice(4)) - Number(b.slice(4)));

  const runs = runDirs
    .map((dir) => join(versionDir, dir, suiteKey))
    .filter((dir) => existsSync(dir))
    .map((dir) => readSuiteRun(dir, errors));

  const repeated = runDirs
    .map((dir) => join(versionDir, dir, `${suiteKey}-again`))
    .filter((dir) => existsSync(dir))
    .map((dir) => readSuiteRun(dir, errors));

  const aggregated = new Map();

  if (runs.length === 0) {
    return { rows: aggregated, runCount: 0 };
  }

  const allKeys = new Set();

  for (const run of runs) {
    for (const key of run.keys()) {
      allKeys.add(key);
    }
  }

  for (const key of allKeys) {
    const whole = runs.map((run) => run.get(key)).filter(Boolean);
    const againRows = repeated.map((run) => run.get(key)).filter(Boolean);
    const isAgain = againRows.length > 0;
    const chosen = isAgain ? againRows : whole;
    const sample = chosen[0];

    aggregated.set(key, {
      operation: sample.operation,
      parameter: sample.parameter,
      method: sample.method,
      value: median(chosen.map((item) => item.mean)),
      spread: spread(chosen.map((item) => item.mean)),
      low: Math.min(...chosen.map((item) => item.mean - item.error)),
      high: Math.max(...chosen.map((item) => item.mean + item.error)),
      allocated: median(chosen.map((item) => item.allocated)),
      again: isAgain,
      wholeSpread: spread(whole.map((item) => item.mean)),
    });
  }

  return { rows: aggregated, runCount: runs.length };
}

function readFirstCall(versionDir, errors) {
  const runDirs = readdirSync(versionDir)
    .filter((entry) => /^run-\d+$/.test(entry) && statSync(join(versionDir, entry)).isDirectory())
    .sort((a, b) => Number(a.slice(4)) - Number(b.slice(4)));

  const grouped = new Map();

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

      if (!grouped.has(library)) {
        grouped.set(library, { times: [], workingSets: [], peaks: [] });
      }

      const bucket = grouped.get(library);
      bucket.times.push(ms);

      if (workingSet !== null) bucket.workingSets.push(workingSet);
      if (peak !== null) bucket.peaks.push(peak);
    }
  }

  const goodb = grouped.get('Goodb');
  const goodbMedian = goodb ? median(goodb.times) : null;

  return [...grouped.entries()].map(([library, data]) => {
    const medMs = median(data.times);

    return {
      library,
      medianMs: medMs,
      samples: data.times.length,
      workingSet: data.workingSets.length > 0 ? median(data.workingSets) : 0,
      peakWorkingSet: data.peaks.length > 0 ? median(data.peaks) : 0,
      vsGoodb:
        goodbMedian && library !== 'Goodb'
          ? medMs < goodbMedian
            ? `${library} ${(goodbMedian / medMs).toFixed(2)}× faster`
            : `Goodb ${(medMs / goodbMedian).toFixed(2)}× faster`
          : '',
    };
  });
}

function readStatements(versionDir) {
  const file = join(versionDir, 'statements.csv');

  if (!existsSync(file)) {
    return [];
  }

  return parseCsv(readFileSync(file, 'utf8')).map((row) => ({
    operation: row.Operation,
    label: operationLabel(row.Operation, row.Parameter ?? ''),
    method: row.Method,
    parameter: row.Parameter ?? '',
    statements: Number(row.Statements ?? 0),
    roundTrips: Number(row.RoundTrips ?? 0),
    resets: Number(row.Resets ?? 0),
    preparedInWarmUp: Number(row.PreparedInWarmUp ?? 0),
    prepared: Number(row.Prepared ?? 0),
  }));
}

function readPing(versionDir) {
  const runDirs = readdirSync(versionDir)
    .filter((entry) => /^run-\d+$/.test(entry) && statSync(join(versionDir, entry)).isDirectory())
    .sort((a, b) => Number(a.slice(4)) - Number(b.slice(4)));

  const lines = [];

  for (const dir of runDirs) {
    const file = join(versionDir, dir, 'ping.txt');

    if (existsSync(file)) {
      lines.push({
        run: dir,
        lines: readFileSync(file, 'utf8').replaceAll('\r\n', '\n').trim().split('\n'),
      });
    }
  }

  return lines;
}

function operationLabel(operation, parameter) {
  const base = OPERATION_LABELS.get(operation) ?? operation;

  if (!parameter) {
    return base;
  }

  const suffix = parameter === '1' ? '1 parent' : `${parameter} parents`;

  return `${base} (${suffix})`;
}

function groupOperations(rowsMap) {
  const groups = new Map();

  for (const row of rowsMap.values()) {
    const groupKey = `${row.operation}\0${row.parameter}`;

    if (!groups.has(groupKey)) {
      groups.set(groupKey, {
        operation: row.operation,
        parameter: row.parameter,
        label: operationLabel(row.operation, row.parameter),
        methods: [],
      });
    }

    groups.get(groupKey).methods.push(row);
  }

  return [...groups.values()].sort((a, b) => {
    const indexA = OPERATION_ORDER.indexOf(a.operation);
    const indexB = OPERATION_ORDER.indexOf(b.operation);
    const rankA = indexA === -1 ? Number.MAX_SAFE_INTEGER : indexA;
    const rankB = indexB === -1 ? Number.MAX_SAFE_INTEGER : indexB;

    if (rankA !== rankB) return rankA - rankB;
    if (a.operation !== b.operation) return a.operation.localeCompare(b.operation);

    return Number(a.parameter || 0) - Number(b.parameter || 0);
  });
}

function buildSuiteView(suiteMeta, summarized) {
  const groups = groupOperations(summarized.rows);
  const summaryRows = [];
  const detailGroups = [];

  for (const group of groups) {
    const goodb = group.methods.find((m) => m.method === 'Goodb');
    const baseline = goodb ?? group.methods[0];

    // Summary compares Goodb against the fastest variant of each peer library.
    if (goodb) {
      const cells = {};

      for (const peer of PEERS) {
        const candidates = group.methods.filter((m) => METHOD_TO_LIBRARY.get(m.method) === peer);

        if (candidates.length === 0) {
          cells[peer] = { verdict: 'none', text: '—', plain: '—' };
          continue;
        }

        const fastest = candidates.reduce((best, item) => (item.value < best.value ? item : best));
        cells[peer] = compareRows(goodb, fastest, peer);
      }

      const anyAgain = group.methods.some((m) => m.again);

      summaryRows.push({
        label: `${group.label}${anyAgain ? ' †' : ''}`,
        goodbTime: formatDuration(goodb.value),
        peers: cells,
      });
    }

    const orderedMethods = [...group.methods].sort((a, b) => {
      if (a.method === baseline.method) return -1;
      if (b.method === baseline.method) return 1;

      const aIsGoodb = a.method.startsWith('Goodb');
      const bIsGoodb = b.method.startsWith('Goodb');

      if (aIsGoodb !== bIsGoodb) return aIsGoodb ? -1 : 1;

      return a.method.localeCompare(b.method);
    });

    detailGroups.push({
      label: group.label,
      operation: group.operation,
      parameter: group.parameter,
      rows: orderedMethods.map((row) => {
        const peerName = METHOD_TO_LIBRARY.get(row.method) ?? row.method;
        const comparison =
          row.method === baseline.method ? { verdict: 'baseline', text: '', plain: '' } : compareRows(baseline, row, peerName);

        return {
          method: `${row.method}${row.again ? ' †' : ''}`,
          time: formatDuration(row.value),
          spread: summarized.runCount > 1 ? formatPercent(row.spread) : '—',
          ratioTime: (row.value / baseline.value).toFixed(2),
          allocated: formatBytes(row.allocated),
          ratioAllocated: baseline.allocated > 0 && row.allocated > 0 ? (row.allocated / baseline.allocated).toFixed(2) : '—',
          comparison,
        };
      }),
    });
  }

  return {
    key: suiteMeta.key,
    title: suiteMeta.title,
    runCount: summarized.runCount,
    summaryRows,
    detailGroups,
  };
}

function collectNoisyRows(suitesRaw) {
  const noisy = [];

  for (const { key, title, summarized } of suitesRaw) {
    if (summarized.runCount <= 1) {
      continue;
    }

    for (const row of summarized.rows.values()) {
      if (row.spread > 0.1 || row.again) {
        noisy.push({
          suite: title,
          suiteKey: key,
          operation: operationLabel(row.operation, row.parameter),
          method: row.method,
          wholeSpread: formatPercent(row.wholeSpread),
          finalSpread: formatPercent(row.spread),
          again: row.again,
        });
      }
    }
  }

  return noisy;
}

/** Reads and validates one version directory under `docs/benchmarks/results/<version>/`. */
export function readVersion(docsDir, version) {
  const versionDir = join(docsDir, RESULTS_DIR, version);
  const relativeDir = `docs/${RESULTS_DIR}/${version}`;
  const errors = [];

  const envFile = join(versionDir, 'environment.txt');
  let environment = { fields: {}, packages: [] };

  if (!existsSync(envFile)) {
    errors.push({ file: `${relativeDir}/environment.txt`, message: `${relativeDir}: missing environment.txt` });
  } else {
    environment = parseEnvironment(envFile);
  }

  const pgVersionFile = join(versionDir, 'postgresql-version.txt');
  const postgresqlVersion = existsSync(pgVersionFile) ? readFileSync(pgVersionFile, 'utf8').trim() : '';

  const uptimeFile = join(versionDir, 'uptime.txt');
  const uptime = existsSync(uptimeFile)
    ? readFileSync(uptimeFile, 'utf8').replaceAll('\r\n', '\n').trim().split('\n').filter(Boolean)
    : [];

  const suitesRaw = SUITES.map((meta) => ({
    ...meta,
    summarized: summarizeSuite(versionDir, meta.key, errors),
  }));

  const suites = suitesRaw
    .filter((entry) => entry.summarized.runCount > 0)
    .map((entry) => buildSuiteView(entry, entry.summarized));

  if (suites.length === 0) {
    errors.push({
      file: relativeDir,
      message: `${relativeDir}: no run-*/{postgresql,postgresql-delay,sqlite} BenchmarkDotNet CSV reports found`,
    });
  }

  const firstCall = readFirstCall(versionDir, errors);
  const statements = readStatements(versionDir);
  const ping = readPing(versionDir);
  const noisy = collectNoisyRows(suitesRaw);

  const isTrial =
    environment.fields.trial === 'true' || version.toLowerCase().includes('trial');
  const isGitHubRunner = environment.fields.runner === 'github-actions';
  const runCount = Math.max(0, ...suitesRaw.map((s) => s.summarized.runCount));

  return {
    version,
    environment,
    postgresqlVersion,
    uptime,
    suites,
    firstCall,
    statements,
    ping,
    noisy,
    isTrial,
    isGitHubRunner,
    runCount,
    errors,
  };
}

/** Validates every version directory under `docs/benchmarks/results/`. */
export function checkBenchmarks(docsDir) {
  const versions = listVersions(docsDir);
  const errors = [];
  const loaded = [];

  for (const version of versions) {
    const data = readVersion(docsDir, version);
    loaded.push(data);
    errors.push(...data.errors);
  }

  return { versions, loaded, errors };
}

/** Renders a full Markdown page for a single measured version (used by `[version].paths.mjs` and tests). */
export function renderVersionMarkdown(data, allVersions, { isLatest = false } = {}) {
  const lines = [];

  lines.push(isLatest ? `# Benchmarks (${data.version})` : `# Benchmarks — ${data.version}`);
  lines.push('');

  if (data.isTrial) {
    lines.push('> [!WARNING]');
    lines.push(
      '> This is a **trial** run (`--job short`, single round) used to verify the pipeline, not an official measurement.',
    );
    lines.push('');
  }

  lines.push(
    'Goodb compared against **Dapper.AOT**, **EF Core** (both standard and compiled/split queries), and **NHibernate** (standard and stateless sessions) on PostgreSQL and in-memory SQLite. Before any benchmark runs, every library is checked to return identical data and leave identical rows in the database. Operations where Goodb is slower are shown beside the ones where it is faster.',
  );
  lines.push('');
  lines.push('> [!NOTE]');
  lines.push(
    '> GitHub Actions runners and other shared machines are noisy: compare the ratios within a single run, never absolute times across two runs. Two rows whose confidence intervals overlap are reported as *level*.',
  );
  lines.push('');

  if (!isLatest && allVersions.length > 0) {
    lines.push(`Viewing archived results for **${data.version}**. See [the latest benchmarks](./) for the most recent version.`);
    lines.push('');
  }

  lines.push('## Summary');
  lines.push('');
  lines.push(
    'Each peer column compares Goodb with the fastest variant of that library for the operation (for example, compiled or split EF Core, stateless NHibernate, or one-command Dapper.AOT). Differences inside the error interval are marked *level*.',
  );
  lines.push('');

  for (const suite of data.suites) {
    if (suite.summaryRows.length === 0) {
      continue;
    }

    lines.push(`### ${suite.title}`);
    lines.push('');
    lines.push(`| Operation | Goodb | ${PEERS.map((p) => `vs ${p}`).join(' | ')} |`);
    lines.push(`| --- | ---: | ${PEERS.map(() => '---').join(' | ')} |`);

    for (const row of suite.summaryRows) {
      lines.push(
        `| ${row.label} | ${row.goodbTime} | ${PEERS.map((p) => row.peers[p].text).join(' | ')} |`,
      );
    }

    lines.push('');
  }

  if (data.firstCall.length > 0) {
    lines.push('## First call (process cold start)');
    lines.push('');
    lines.push('Time from process start until the first row is read from PostgreSQL, plus process memory.');
    lines.push('');
    lines.push('| Library | Median | Working set | Peak working set | Result |');
    lines.push('| --- | ---: | ---: | ---: | --- |');

    for (const row of data.firstCall) {
      lines.push(
        `| ${row.library} | ${row.medianMs.toFixed(1)} ms | ${formatBytes(row.workingSet)} | ${formatBytes(row.peakWorkingSet)} | ${row.vsGoodb} |`,
      );
    }

    lines.push('');
  }

  lines.push('## Detailed tables');
  lines.push('');

  for (const suite of data.suites) {
    lines.push(`### ${suite.title} (all variants)`);
    lines.push('');

    for (const group of suite.detailGroups) {
      lines.push(`#### ${group.label}`);
      lines.push('');
      lines.push('| Method | Time | Runs apart | × Goodb | Allocated | × Goodb | Result |');
      lines.push('| --- | ---: | ---: | ---: | ---: | ---: | --- |');

      for (const row of group.rows) {
        lines.push(
          `| ${row.method} | ${row.time} | ${row.spread} | ${row.ratioTime} | ${row.allocated} | ${row.ratioAllocated} | ${row.comparison.text} |`,
        );
      }

      lines.push('');
    }
  }

  if (data.statements.length > 0) {
    lines.push('## Statements and round trips on the wire');
    lines.push('');
    lines.push('| Operation | Method | Statements | Round trips | Resets | Prepared |');
    lines.push('| --- | --- | ---: | ---: | ---: | ---: |');

    for (const row of data.statements) {
      lines.push(
        `| ${row.label} | ${row.method} | ${row.statements} | ${row.roundTrips} | ${row.resets} | ${row.prepared} |`,
      );
    }

    lines.push('');
  }

  if (data.noisy.length > 0) {
    lines.push('## Noisy rows');
    lines.push('');
    lines.push('Rows whose means varied by more than 10% across runs (or that were re-measured individually).');
    lines.push('');
    lines.push('| Suite | Operation | Method | Whole-run spread | Final spread | Re-measured |');
    lines.push('| --- | --- | --- | ---: | ---: | --- |');

    for (const row of data.noisy) {
      lines.push(
        `| ${row.suite} | ${row.operation} | ${row.method} | ${row.wholeSpread} | ${row.finalSpread} | ${row.again ? 'yes' : 'no'} |`,
      );
    }

    lines.push('');
  }

  lines.push('## Environment');
  lines.push('');
  lines.push('| Field | Value |');
  lines.push('| --- | --- |');

  for (const [key, value] of Object.entries(data.environment.fields)) {
    lines.push(`| ${key} | \`${value}\` |`);
  }

  if (data.postgresqlVersion) {
    lines.push(`| PostgreSQL | \`${data.postgresqlVersion}\` |`);
  }

  lines.push('');

  if (data.environment.packages.length > 0) {
    lines.push('### Library versions');
    lines.push('');
    lines.push('| Package | Version |');
    lines.push('| --- | --- |');

    for (const pkg of data.environment.packages) {
      lines.push(`| \`${pkg.name}\` | \`${pkg.version}\` |`);
    }

    lines.push('');
  }

  if (data.ping.length > 0) {
    lines.push('### Relay latency check');
    lines.push('');

    for (const entry of data.ping) {
      lines.push(`- **${entry.run}**: ${entry.lines.join('; ')}`);
    }

    lines.push('');
  }

  if (data.uptime.length > 0) {
    lines.push('### Machine load during runs');
    lines.push('');
    lines.push('```text');

    for (const line of data.uptime) {
      lines.push(line);
    }

    lines.push('```');
    lines.push('');
  }

  const others = allVersions.filter((v) => v !== data.version);

  if (others.length > 0) {
    lines.push('## Previous versions');
    lines.push('');

    for (const other of others) {
      lines.push(`- [${other}](./${other}.html)`);
    }

    lines.push('');
  }

  return `${lines.join('\n')}\n`;
}
