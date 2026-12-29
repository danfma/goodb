// Statistical aggregation, confidence-interval comparison, and view-model construction for stored
// benchmark results read by `reader.mjs`.

export const PEERS = ['Dapper.AOT', 'EF Core', 'NHibernate'];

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

export function operationLabel(operation, parameterName, parameterValue) {
  const base = OPERATION_LABELS.get(operation) ?? operation;

  if (!parameterValue) {
    return base;
  }

  if (!parameterName || parameterName === 'Parents') {
    const suffix = parameterValue === '1' ? '1 parent' : `${parameterValue} parents`;

    return `${base} (${suffix})`;
  }

  return `${base} (${parameterName}=${parameterValue})`;
}

/**
 * Compares a baseline row against a peer row using non-overlapping confidence intervals.
 * Two rows whose intervals overlap are reported as `level`; otherwise the faster side and ratio are named.
 */
export function compareRows(baseline, peer, peerName, baselineName = 'Goodb') {
  if (baseline.high >= peer.low && peer.high >= baseline.low) {
    return { verdict: 'level', ratio: peer.value / baseline.value, text: '*level*' };
  }

  if (baseline.value < peer.value) {
    const ratio = peer.value / baseline.value;

    return {
      verdict: 'baseline',
      ratio,
      text: `**${baselineName} ${ratio.toFixed(2)}× faster**`,
    };
  }

  const ratio = baseline.value / peer.value;

  return {
    verdict: 'peer',
    ratio,
    text: `${peerName} ${ratio.toFixed(2)}× faster`,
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
      parameterName: sample.parameterName,
      parameterValue: sample.parameterValue,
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

  return { rows: aggregated, runCount: rawSuite.runs.length };
}

function groupOperations(rowsMap) {
  const groups = new Map();

  for (const row of rowsMap.values()) {
    const groupKey = `${row.operation}\0${row.parameterName}\0${row.parameterValue}`;

    if (!groups.has(groupKey)) {
      groups.set(groupKey, {
        operation: row.operation,
        parameterName: row.parameterName,
        parameterValue: row.parameterValue,
        label: operationLabel(row.operation, row.parameterName, row.parameterValue),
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

    const numA = Number(a.parameterValue);
    const numB = Number(b.parameterValue);

    if (Number.isFinite(numA) && Number.isFinite(numB) && numA !== numB) {
      return numA - numB;
    }

    return a.parameterValue.localeCompare(b.parameterValue);
  });
}

function buildSuiteReport(rawSuite, summarized) {
  const groups = groupOperations(summarized.rows);
  const summaryRows = [];
  const detailGroups = [];

  for (const group of groups) {
    const goodb = group.methods.find((m) => m.method === 'Goodb');
    const baseline = goodb ?? group.methods[0];

    if (goodb) {
      const cells = {};

      for (const peer of PEERS) {
        const candidates = group.methods.filter((m) => METHOD_TO_LIBRARY.get(m.method) === peer);

        if (candidates.length === 0) {
          cells[peer] = { verdict: 'none', text: '—' };
          continue;
        }

        const fastest = candidates.reduce((best, item) => (item.value < best.value ? item : best));
        cells[peer] = compareRows(goodb, fastest, peer, 'Goodb');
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
      baselineMethod: baseline.method,
      rows: orderedMethods.map((row) => {
        const peerName = METHOD_TO_LIBRARY.get(row.method) ?? row.method;
        const comparison =
          row.method === baseline.method
            ? { verdict: 'baseline', text: '' }
            : compareRows(baseline, row, peerName, baseline.method);

        return {
          method: `${row.method}${row.again ? ' †' : ''}`,
          time: formatDuration(row.value),
          spread: summarized.runCount > 1 ? formatPercent(row.spread) : '—',
          ratioTime: (row.value / baseline.value).toFixed(2),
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
    title: rawSuite.title,
    runCount: summarized.runCount,
    summaryRows,
    detailGroups,
  };
}

function summarizeFirstCall(entries) {
  const grouped = new Map();

  for (const entry of entries) {
    if (!grouped.has(entry.library)) {
      grouped.set(entry.library, { times: [], workingSets: [], peaks: [] });
    }

    const bucket = grouped.get(entry.library);
    bucket.times.push(entry.ms);

    if (entry.workingSet !== null) bucket.workingSets.push(entry.workingSet);
    if (entry.peak !== null) bucket.peaks.push(entry.peak);
  }

  const goodb = grouped.get('Goodb');
  const goodbMedian = goodb ? median(goodb.times) : null;

  return [...grouped.entries()].map(([library, data]) => {
    const medMs = median(data.times);

    return {
      library,
      medianMs: medMs.toFixed(1),
      workingSet: formatBytes(data.workingSets.length > 0 ? median(data.workingSets) : 0),
      peakWorkingSet: formatBytes(data.peaks.length > 0 ? median(data.peaks) : 0),
      vsGoodb:
        goodbMedian && library !== 'Goodb'
          ? medMs < goodbMedian
            ? `${library} ${(goodbMedian / medMs).toFixed(2)}× faster`
            : `**Goodb ${(medMs / goodbMedian).toFixed(2)}× faster**`
          : '',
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
          suite: rawSuite.title,
          operation: operationLabel(row.operation, row.parameterName, row.parameterValue),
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

/** Transforms raw version files into a complete formatted benchmark report. */
export function summarizeVersion(raw) {
  const suitesWithRaw = raw.suites.map((rawSuite) => ({
    rawSuite,
    summarized: aggregateSuite(rawSuite),
  }));

  const suites = suitesWithRaw
    .filter((entry) => entry.summarized.runCount > 0)
    .map((entry) => buildSuiteReport(entry.rawSuite, entry.summarized));

  const statements = raw.statements.map((row) => ({
    ...row,
    label: operationLabel(row.operation, '', row.parameter),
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
    isTrial: raw.isTrial,
    isGitHubRunner: raw.isGitHubRunner,
    errors: raw.errors,
  };
}
