// Pure Markdown section formatters shared by the Use Goodb summary route (`docs/benchmarks/`)
// and the Contribute full-report route (`docs/contributing/benchmarks/`).
import { PEERS } from './summary.mjs';

/** Formats a single Goodb-vs-peer comparison cell. */
export function formatComparison(comparison) {
  switch (comparison.verdict) {
    case 'none':
      return '—';
    case 'self':
      return '';
    case 'level':
      return '*level*';
    case 'baseline':
      return `**${comparison.winner} ${comparison.ratio.toFixed(2)}× faster**`;
    case 'peer':
      return `${comparison.winner} ${comparison.ratio.toFixed(2)}× faster`;
    default:
      return '';
  }
}

/** Appends the re-measurement marker `†` when an operation was re-measured individually. */
export function markReMeasured(text, reMeasured) {
  return reMeasured ? `${text} †` : text;
}

/** Appends the shared comparative benchmark introduction and ratio guidance. */
export function pushBenchmarkIntro(lines) {
  lines.push(
    'Goodb compared against **Dapper.AOT**, **EF Core** (both standard and compiled/split queries), and **NHibernate** (standard and stateless sessions) across PostgreSQL, PostgreSQL with a simulated 1 ms network round-trip delay, in-memory SQLite, and process cold start (first call). Before any benchmark runs, every library is checked to return identical data and leave identical rows in the database. Operations where Goodb is slower are published beside the ones where it is faster.',
  );
  lines.push('');
  lines.push(
    '> GitHub Actions runners and other shared machines are noisy: compare the **ratios within a single run**, never absolute times across two runs. Two rows whose confidence intervals overlap are reported as *level*.',
  );
  lines.push('');
}

/** Appends the summary comparison tables and cold-start table shared by both routes. */
export function pushSummarySections(lines, report, { noisyHref = '#noisy-rows' } = {}) {
  lines.push('## Summary');
  lines.push('');
  lines.push(
    'Each peer column compares Goodb with the fastest variant of that library for the operation (for example, compiled or split EF Core, stateless NHibernate, or one-command Dapper.AOT). Differences inside the confidence interval are marked *level*.',
  );
  lines.push('');

  for (const suite of report.suites) {
    if (suite.summaryRows.length === 0) {
      continue;
    }

    lines.push(`### ${suite.title}`);
    lines.push('');
    lines.push(`| Operation | Goodb | ${PEERS.map((p) => `vs ${p}`).join(' | ')} |`);
    lines.push(`| --- | ---: | ${PEERS.map(() => '---').join(' | ')} |`);

    for (const row of suite.summaryRows) {
      const label = markReMeasured(row.label, row.reMeasured);
      const cells = PEERS.map((p) => formatComparison(row.peers[p])).join(' | ');
      lines.push(`| ${label} | ${row.goodbTime} | ${cells} |`);
    }

    lines.push('');
  }

  if (report.suites.some((suite) => suite.summaryRows.some((row) => row.reMeasured))) {
    lines.push(
      `Rows marked \`†\` were re-measured individually after varying by more than 10% across full rounds (see [Noisy rows](${noisyHref})).`,
    );
    lines.push('');
  }

  if (report.firstCall.length > 0) {
    lines.push('## First call (process cold start)');
    lines.push('');
    lines.push(
      'Median time from process start until the first row is read from PostgreSQL, plus process memory. Overlapping ranges across rounds (or equal medians) are reported as *level*. A Native AOT row is compared with Goodb (Native AOT), a JIT row with Goodb, and Goodb (Native AOT) with Goodb.',
    );
    lines.push('');
    lines.push(
      'EF Core and NHibernate have no Native AOT row: the documentation of EF Core calls its Native AOT support experimental and not yet suited for production, and NHibernate generates proxy classes at run time, which a Native AOT program cannot do.',
    );
    lines.push('');
    lines.push(
      'EF Core documents compiled models for the start of applications with large models; the model of this program has one entity, and it uses no compiled model.',
    );
    lines.push('');
    lines.push('| Library | Median | Working set | Peak working set | Result |');
    lines.push('| --- | ---: | ---: | ---: | --- |');

    for (const row of report.firstCall) {
      lines.push(
        `| ${row.library} | ${row.medianMs} ms | ${row.workingSet} | ${row.peakWorkingSet} | ${formatComparison(row.comparison)} |`,
      );
    }

    lines.push('');
  }
}
