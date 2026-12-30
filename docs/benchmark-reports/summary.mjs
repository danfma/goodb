// Statistical aggregation, confidence-interval comparison, and view-model construction for stored
// benchmark results read by `reader.mjs`. Emits pure structured data; shared Markdown formatting
// lives in `markdown.mjs`, with route renderers in `../benchmarks/summary-render.mjs` and
// `../contributing/benchmarks/full-render.mjs`.

export const PEERS = ['Dapper.AOT', 'EF Core', 'NHibernate'];

const SUITE_TITLES = new Map([
  ['postgresql', 'PostgreSQL, client and server on one machine'],
  ['postgresql-delay', 'PostgreSQL, 1 ms per round trip'],
  ['sqlite', 'SQLite, in memory'],
]);

function suiteTitle(key) {
  return SUITE_TITLES.get(key) ?? key;
}

const METHOD_TO_LIBRARY = new Map([
  ['DapperAot', 'Dapper.AOT'],
  ['DapperAotPerLevel', 'Dapper.AOT'],
  ['DapperAotOneCommand', 'Dapper.AOT'],
  ['DapperAotComposed', 'Dapper.AOT'],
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

/** Parses a `statements.csv` Parameter cell (such as `Parents=20` or `A=1, B=2`) into parameter pairs. */
export function parseStatementParameters(raw) {
  if (!raw) {
    return [];
  }

  return raw
    .split(',')
    .map((part) => part.trim())
    .filter(Boolean)
    .map((part) => {
      const eq = part.indexOf('=');

      return eq === -1
        ? { name: '', value: part }
        : { name: part.slice(0, eq).trim(), value: part.slice(eq + 1).trim() };
    });
}

/** Formats an operation name with its `[Params]` list without assuming a parameter is `Parents`. */
export function operationLabel(operation, parameters = []) {
  const base = OPERATION_LABELS.get(operation) ?? operation;

  if (parameters.length === 0) {
    return base;
  }

  if (parameters.length === 1 && parameters[0].name === 'Parents') {
    const value = parameters[0].value;
    const suffix = value === '1' ? '1 parent' : `${value} parents`;

    return `${base} (${suffix})`;
  }

  const formatted = parameters
    .map((entry) => (entry.name ? `${entry.name}=${entry.value}` : entry.value))
    .join(', ');

  return `${base} (${formatted})`;
}

/**
 * Compares a baseline row against a peer row using non-overlapping confidence intervals.
 * Returns structured data: `verdict` (`'level'`, `'baseline'`, or `'peer'`), `ratio`, and `winner`.
 */
export function compareRows(baseline, peer, peerName, baselineName = 'Goodb') {
  if (baseline.value <= 0 || peer.value <= 0) {
    return {
      verdict: 'level',
      ratio: 1,
      winner: null,
      baselineName,
      peerName,
    };
  }

  if (baseline.high >= peer.low && peer.high >= baseline.low) {
    return {
      verdict: 'level',
      ratio: peer.value / baseline.value,
      winner: null,
      baselineName,
      peerName,
    };
  }

  if (baseline.value < peer.value) {
    return {
      verdict: 'baseline',
      ratio: peer.value / baseline.value,
      winner: baselineName,
      baselineName,
      peerName,
    };
  }

  return {
    verdict: 'peer',
    ratio: baseline.value / peer.value,
    winner: peerName,
    baselineName,
    peerName,
  };
}

function aggregateSuite(rawSuite) {
  const aggregated = new Map();

  if (rawSuite.runs.length === 0) {
    return { rows: aggregated, runCount: 0 };
  }

  const allKeys = new Set();

  for (const run of rawSuite.runs) {
    for (const key of run.keys()) {
      allKeys.add(key);
    }
  }

  for (const key of allKeys) {
    const whole = rawSuite.runs.map((run) => run.get(key)).filter(Boolean);
    const againRows = rawSuite.repeated.map((run) => run.get(key)).filter(Boolean);
    const isAgain = againRows.length > 0;
    const chosen = isAgain ? againRows : whole;
    const sample = chosen[0];

    aggregated.set(key, {
      operation: sample.operation,
      parameters: sample.parameters,
      method: sample.method,
      value: median(chosen.map((item) => item.mean)),
      sampleCount: chosen.length,
      spread: spread(chosen.map((item) => item.mean)),
      low: Math.min(...chosen.map((item) => item.mean - item.error)),
      high: Math.max(...chosen.map((item) => item.mean + item.error)),
      allocated: median(chosen.map((item) => item.allocated)),
      again: isAgain,
      wholeSpread: spread(whole.map((item) => item.mean)),
    });
  }

  return { rows: aggregated, runCount: rawSuite.runs.length };
}

function compareParameters(left, right) {
  const length = Math.max(left.length, right.length);

  for (let i = 0; i < length; i++) {
    if (i >= left.length) return -1;
    if (i >= right.length) return 1;

    if (left[i].name !== right[i].name) {
      return left[i].name.localeCompare(right[i].name);
    }

    const numA = Number(left[i].value);
    const numB = Number(right[i].value);

    if (Number.isFinite(numA) && Number.isFinite(numB) && numA !== numB) {
      return numA - numB;
    }

    if (left[i].value !== right[i].value) {
      return left[i].value.localeCompare(right[i].value);
    }
  }

  return 0;
}

function groupOperations(rowsMap) {
  const groups = new Map();

  for (const row of rowsMap.values()) {
    const paramKey = row.parameters.map((entry) => `${entry.name}=${entry.value}`).join('\0');
    const groupKey = `${row.operation}\0${paramKey}`;

    if (!groups.has(groupKey)) {
      groups.set(groupKey, {
        operation: row.operation,
        parameters: row.parameters,
        label: operationLabel(row.operation, row.parameters),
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

    return compareParameters(a.parameters, b.parameters);
  });
}

function buildSuiteReport(rawSuite, summarized, unmappedMethods) {
  const groups = groupOperations(summarized.rows);
  const summaryRows = [];
  const detailGroups = [];

  for (const group of groups) {
    const goodb = group.methods.find((m) => m.method === 'Goodb');
    const baseline = goodb ?? group.methods[0];

    if (goodb) {
      for (const row of group.methods) {
        if (!row.method.startsWith('Goodb') && !METHOD_TO_LIBRARY.has(row.method)) {
          unmappedMethods.push({
            suite: rawSuite.key,
            operation: group.operation,
            method: row.method,
          });
        }
      }

      const cells = {};

      for (const peer of PEERS) {
        const candidates = group.methods.filter((m) => METHOD_TO_LIBRARY.get(m.method) === peer);

        if (candidates.length === 0) {
          cells[peer] = { verdict: 'none', ratio: null, winner: null, baselineName: 'Goodb', peerName: peer };
          continue;
        }

        const fastest = candidates.reduce((best, item) => (item.value < best.value ? item : best));
        cells[peer] = compareRows(goodb, fastest, peer, 'Goodb');
      }

      summaryRows.push({
        label: group.label,
        reMeasured: group.methods.some((m) => m.again),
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
      baselineMethod: baseline.method,
      rows: orderedMethods.map((row) => {
        const peerName = METHOD_TO_LIBRARY.get(row.method) ?? row.method;
        const comparison =
          row.method === baseline.method
            ? { verdict: 'self', ratio: 1, winner: null, baselineName: baseline.method, peerName }
            : compareRows(baseline, row, peerName, baseline.method);

        return {
          method: row.method,
          reMeasured: row.again,
          time: formatDuration(row.value),
          spread: row.sampleCount > 1 ? formatPercent(row.spread) : '—',
          ratioTime: baseline.value > 0 ? (row.value / baseline.value).toFixed(2) : '—',
          allocated: formatBytes(row.allocated),
          ratioAllocated:
            baseline.allocated > 0 && row.allocated > 0
              ? (row.allocated / baseline.allocated).toFixed(2)
              : '—',
          comparison,
        };
      }),
    });
  }

  return {
    key: rawSuite.key,
    title: suiteTitle(rawSuite.key),
    runCount: summarized.runCount,
    summaryRows,
    detailGroups,
  };
}

const NATIVE_AOT = ' (Native AOT)';

/**
 * The first-call row that a row is compared with: a Native AOT peer with Goodb published the same way, and every
 * other row (Goodb's own Native AOT one too) with Goodb on the JIT.
 */
function firstCallBaseline(library) {
  return library.endsWith(NATIVE_AOT) && library !== `Goodb${NATIVE_AOT}` ? `Goodb${NATIVE_AOT}` : 'Goodb';
}

function summarizeFirstCall(entries) {
  const grouped = new Map();

  for (const entry of entries) {
    if (!grouped.has(entry.library)) {
      grouped.set(entry.library, { byRun: new Map(), times: [], workingSets: [], peaks: [] });
    }

    const bucket = grouped.get(entry.library);
    const runKey = entry.run ?? 'run-1';

    if (!bucket.byRun.has(runKey)) {
      bucket.byRun.set(runKey, []);
    }

    bucket.byRun.get(runKey).push(entry.ms);
    bucket.times.push(entry.ms);

    if (entry.workingSet !== null) bucket.workingSets.push(entry.workingSet);
    if (entry.peak !== null) bucket.peaks.push(entry.peak);
  }

  const runMediansOf = (bucket) => [...bucket.byRun.values()].map((samples) => median(samples));

  return [...grouped.entries()].map(([library, data]) => {
    const medMs = median(data.times);
    const peerRunMedians = runMediansOf(data);
    const baselineName = firstCallBaseline(library);
    const goodb = grouped.get(baselineName);
    let comparison = { verdict: 'self', ratio: 1, winner: null, baselineName, peerName: library };

    if (library !== 'Goodb' && !goodb) {
      comparison = { verdict: 'none', ratio: null, winner: null, baselineName, peerName: library };
    } else if (library !== 'Goodb') {
      const goodbRunMedians = runMediansOf(goodb);
      const goodbMedian = median(goodb.times);
      const goodbMin = Math.min(...goodbRunMedians);
      const goodbMax = Math.max(...goodbRunMedians);
      const peerMin = Math.min(...peerRunMedians);
      const peerMax = Math.max(...peerRunMedians);
      const rangesOverlap =
        peerRunMedians.length > 1 && goodbRunMedians.length > 1 && goodbMax >= peerMin && peerMax >= goodbMin;

      if (medMs <= 0 || goodbMedian <= 0 || medMs === goodbMedian || rangesOverlap) {
        comparison = {
          verdict: 'level',
          ratio: goodbMedian > 0 && medMs > 0 ? medMs / goodbMedian : 1,
          winner: null,
          baselineName,
          peerName: library,
        };
      } else if (medMs < goodbMedian) {
        comparison = {
          verdict: 'peer',
          ratio: goodbMedian / medMs,
          winner: library,
          baselineName,
          peerName: library,
        };
      } else {
        comparison = {
          verdict: 'baseline',
          ratio: medMs / goodbMedian,
          winner: baselineName,
          baselineName,
          peerName: library,
        };
      }
    }

    return {
      library,
      medianMs: medMs.toFixed(1),
      workingSet: formatBytes(data.workingSets.length > 0 ? median(data.workingSets) : 0),
      peakWorkingSet: formatBytes(data.peaks.length > 0 ? median(data.peaks) : 0),
      comparison,
    };
  });
}

function collectNoisyRows(suitesWithRaw) {
  const noisy = [];

  for (const { rawSuite, summarized } of suitesWithRaw) {
    if (summarized.runCount <= 1) {
      continue;
    }

    for (const row of summarized.rows.values()) {
      if (row.spread > 0.1 || row.again) {
        noisy.push({
          suite: suiteTitle(rawSuite.key),
          operation: operationLabel(row.operation, row.parameters),
          method: row.method,
          wholeSpread: formatPercent(row.wholeSpread),
          finalSpread: row.sampleCount > 1 ? formatPercent(row.spread) : '—',
          again: row.again,
        });
      }
    }
  }

  return noisy;
}

/** Transforms raw version files into a complete structured benchmark report. */
export function summarizeVersion(raw) {
  const suitesWithRaw = raw.suites.map((rawSuite) => ({
    rawSuite,
    summarized: aggregateSuite(rawSuite),
  }));

  const unmappedMethods = [];
  const suites = suitesWithRaw
    .filter((entry) => entry.summarized.runCount > 0)
    .map((entry) => buildSuiteReport(entry.rawSuite, entry.summarized, unmappedMethods));

  const statements = raw.statements.map((row) => ({
    ...row,
    label: operationLabel(row.operation, parseStatementParameters(row.parameter)),
  }));

  return {
    version: raw.version,
    environment: raw.environment,
    postgresqlVersion: raw.postgresqlVersion,
    uptime: raw.uptime,
    suites,
    firstCall: summarizeFirstCall(raw.firstCallEntries),
    statements,
    ping: raw.ping,
    noisy: collectNoisyRows(suitesWithRaw),
    unmappedMethods,
    isTrial: raw.isTrial,
    isGitHubRunner: raw.isGitHubRunner,
    errors: raw.errors,
  };
}

/** Validates summarized data for unmapped peer methods that would be silently dropped from summary tables. */
export function validateVersionReport(raw) {
  const report = summarizeVersion(raw);
  const seen = new Set();
  const errors = [];

  for (const entry of report.unmappedMethods) {
    const key = `${entry.suite}\0${entry.operation}\0${entry.method}`;

    if (seen.has(key)) {
      continue;
    }

    seen.add(key);
    errors.push({
      file: raw.relativeDir,
      message: `${raw.relativeDir}: unmapped peer method '${entry.method}' in ${entry.suite}/${entry.operation}; map it in METHOD_TO_LIBRARY`,
    });
  }

  return errors;
}
