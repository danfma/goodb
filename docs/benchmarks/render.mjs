// Single Markdown + HTML renderer shared by `docs/benchmarks/index.md` and `docs/benchmarks/[version].md`
// so both pages stay structurally identical without duplicating layout or formatting logic.
import MarkdownIt from 'markdown-it';
import { githubAnchor } from '../markdown/pages.mjs';
import { PEERS } from './summary.mjs';

const markdown = createMarkdownRenderer();

function createMarkdownRenderer() {
  const md = new MarkdownIt({ html: true });
  const defaultHeadingOpen =
    md.renderer.rules.heading_open ?? ((tokens, idx, options, _env, self) => self.renderToken(tokens, idx, options));

  md.renderer.rules.heading_open = (tokens, idx, options, env, self) => {
    const inline = tokens[idx + 1];
    const title = inline?.children?.map((child) => child.content).join('') ?? '';

    if (title) {
      const counts = env.slugCounts ?? (env.slugCounts = new Map());
      const base = githubAnchor(title);
      const seen = counts.get(base) ?? 0;
      counts.set(base, seen + 1);
      tokens[idx].attrSet('id', seen === 0 ? base : `${base}-${seen}`);
    }

    return defaultHeadingOpen(tokens, idx, options, env, self);
  };

  return md;
}

function formatComparison(comparison) {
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

function markReMeasured(text, reMeasured) {
  return reMeasured ? `${text} †` : text;
}

/** Renders Markdown to HTML with GitHub-compatible heading anchors matching VitePress. */
export function renderMarkdownToHtml(source) {
  return markdown.render(source, {});
}

/** Renders the empty state when no benchmark results have been published under `docs/benchmarks/results/`. */
export function renderEmptyMarkdown({ includeHeading = true } = {}) {
  const lines = [];

  if (includeHeading) {
    lines.push('# Benchmarks');
    lines.push('');
  }

  lines.push(
    'Goodb compared against **Dapper.AOT**, **EF Core** (both standard and compiled/split queries), and **NHibernate** (standard and stateless sessions) across PostgreSQL, PostgreSQL with a simulated 1 ms network round-trip delay, in-memory SQLite, and process cold start (first call). Before any benchmark runs, every library is checked to return identical data and leave identical rows in the database. Operations where Goodb is slower are published beside the ones where it is faster.',
  );
  lines.push('');
  lines.push(
    '> GitHub Actions runners and other shared machines are noisy: compare the **ratios within a single run**, never absolute times across two runs. Two rows whose confidence intervals overlap are reported as *level*.',
  );
  lines.push('');
  lines.push('## No published measurements yet');
  lines.push('');
  lines.push(
    'Comparative benchmarks are run by hand on a quiet Linux machine with Docker and committed under `docs/benchmarks/results/<version>/` in a pull request. This page is generated automatically from those stored BenchmarkDotNet CSV reports and environment files when the documentation site is built.',
  );
  lines.push('');
  lines.push('## Running the suite');
  lines.push('');
  lines.push('On a quiet Linux machine with Docker and the .NET SDK:');
  lines.push('');
  lines.push('```sh');
  lines.push('tooling/benchmarks/run-all.sh 0.1.0-alpha.2');
  lines.push('```');
  lines.push('');
  lines.push('For a quick end-to-end trial (one round with `--job short`, marked as a trial):');
  lines.push('');
  lines.push('```sh');
  lines.push('tooling/benchmarks/run-all.sh --trial 0.1.0-alpha.2-trial');
  lines.push('```');
  lines.push('');
  lines.push(
    'You can also trigger the manual **Benchmarks** GitHub Actions workflow (`.github/workflows/benchmarks.yml`, `workflow_dispatch`), which runs the same command and uploads the results folder as an artifact.',
  );
  lines.push('');

  return `${lines.join('\n')}\n`;
}

/** Renders a full benchmark report page for one measured version. */
export function renderVersionMarkdown(
  report,
  allVersions,
  { isLatest = false, latestVersion = null, includeHeading = true } = {},
) {
  const lines = [];

  if (includeHeading) {
    lines.push(isLatest ? `# Benchmarks (${report.version})` : `# Benchmarks — ${report.version}`);
    lines.push('');
  }

  if (report.isTrial) {
    lines.push(
      `> **Trial run:** Results for \`${report.version}\` are from a short trial run (\`--job short\`, single round) used to verify the pipeline, not an official measurement.`,
    );
    lines.push('');
  }

  lines.push(
    'Goodb compared against **Dapper.AOT**, **EF Core** (both standard and compiled/split queries), and **NHibernate** (standard and stateless sessions) across PostgreSQL, PostgreSQL with a simulated 1 ms network round-trip delay, in-memory SQLite, and process cold start (first call). Before any benchmark runs, every library is checked to return identical data and leave identical rows in the database. Operations where Goodb is slower are published beside the ones where it is faster.',
  );
  lines.push('');
  lines.push(
    '> GitHub Actions runners and other shared machines are noisy: compare the **ratios within a single run**, never absolute times across two runs. Two rows whose confidence intervals overlap are reported as *level*.',
  );
  lines.push('');

  if (isLatest) {
    lines.push(`Showing results for **${report.version}** ([permalink](./${report.version}.html)).`);
    lines.push('');
  } else {
    const target = latestVersion ? ` (${latestVersion})` : '';
    lines.push(`Viewing archived results for **${report.version}**. See [the latest benchmarks](./)${target}.`);
    lines.push('');
  }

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
    lines.push('Rows marked `†` were re-measured individually after varying by more than 10% across full rounds (see [Noisy rows](#noisy-rows)).');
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

  lines.push('## Detailed tables');
  lines.push('');

  for (const suite of report.suites) {
    lines.push(`### ${suite.title} (all variants)`);
    lines.push('');

    for (const group of suite.detailGroups) {
      const ratioHeader = `× ${group.baselineMethod}`;

      lines.push(`#### ${group.label}`);
      lines.push('');
      lines.push(`| Method | Time | Runs apart | ${ratioHeader} | Allocated | ${ratioHeader} | Result |`);
      lines.push('| --- | ---: | ---: | ---: | ---: | ---: | --- |');

      for (const row of group.rows) {
        const method = markReMeasured(row.method, row.reMeasured);
        lines.push(
          `| ${method} | ${row.time} | ${row.spread} | ${row.ratioTime} | ${row.allocated} | ${row.ratioAllocated} | ${formatComparison(row.comparison)} |`,
        );
      }

      lines.push('');
    }
  }

  if (report.statements.length > 0) {
    lines.push('## Statements and round trips on the wire');
    lines.push('');
    lines.push('| Operation | Method | Statements | Round trips | Resets | Prepared (warm-up) | Prepared (call) |');
    lines.push('| --- | --- | ---: | ---: | ---: | ---: | ---: |');

    for (const row of report.statements) {
      lines.push(
        `| ${row.label} | ${row.method} | ${row.statements} | ${row.roundTrips} | ${row.resets} | ${row.preparedInWarmUp} | ${row.prepared} |`,
      );
    }

    lines.push('');
  }

  if (report.noisy.length > 0) {
    lines.push('## Noisy rows');
    lines.push('');
    lines.push('Rows whose means varied by more than 10% across runs (or that were re-measured individually).');
    lines.push('');
    lines.push('| Suite | Operation | Method | Whole-run spread | Final spread | Re-measured |');
    lines.push('| --- | --- | --- | ---: | ---: | --- |');

    for (const row of report.noisy) {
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

  for (const [key, value] of Object.entries(report.environment.fields)) {
    lines.push(`| ${key} | \`${value}\` |`);
  }

  if (report.postgresqlVersion) {
    lines.push(`| PostgreSQL | \`${report.postgresqlVersion}\` |`);
  }

  lines.push('');

  if (report.environment.packages.length > 0) {
    lines.push('### Library versions');
    lines.push('');
    lines.push('| Package | Version |');
    lines.push('| --- | --- |');

    for (const pkg of report.environment.packages) {
      lines.push(`| \`${pkg.name}\` | \`${pkg.version}\` |`);
    }

    lines.push('');
  }

  if (report.ping.length > 0) {
    lines.push('### Relay latency check');
    lines.push('');

    for (const entry of report.ping) {
      lines.push(`- **${entry.run}**: ${entry.lines.join('; ')}`);
    }

    lines.push('');
  }

  if (report.uptime.length > 0) {
    lines.push('### Machine load during runs');
    lines.push('');
    lines.push('```text');

    for (const line of report.uptime) {
      lines.push(line);
    }

    lines.push('```');
    lines.push('');
  }

  const others = allVersions.filter((v) => v !== report.version);

  if (others.length > 0) {
    lines.push(isLatest ? '## Previous versions' : '## Other measured versions');
    lines.push('');

    for (const other of others) {
      lines.push(`- [${other}](./${other}.html)`);
    }

    lines.push('');
  }

  return `${lines.join('\n')}\n`;
}
