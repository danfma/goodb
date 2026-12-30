// Contribute benchmark report renderer (`docs/contributing/benchmarks/`):
// renders the full per-variant tables, wire counts, noisy rows, environment metadata,
// archived version links, and instructions for running the benchmark suites.
import {
  formatComparison,
  markReMeasured,
  pushBenchmarkIntro,
  pushSummarySections,
} from '../../benchmark-reports/markdown.mjs';

function pushRunningSuite(lines) {
  lines.push('## Running the suite');
  lines.push('');
  lines.push(
    'Benchmark projects live in `tests/Goodb.Benchmarks` (SQLite) and `tests/Goodb.Benchmarks.PostgreSql` (PostgreSQL and cold start). Results are committed under `docs/benchmarks/results/<version>/` and rendered automatically when the site is built.',
  );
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
}

/** Renders the contributor empty state when no benchmark results exist under `docs/benchmarks/results/`. */
export function renderContributeEmptyMarkdown({ includeHeading = true } = {}) {
  const lines = [];

  if (includeHeading) {
    lines.push('# Benchmarks and raw tables');
    lines.push('');
  }

  pushBenchmarkIntro(lines);
  lines.push('## No published measurements yet');
  lines.push('');
  lines.push(
    'Comparative benchmarks are run by hand on a quiet Linux machine with Docker and committed under `docs/benchmarks/results/<version>/` in a pull request. This page is generated automatically from those stored BenchmarkDotNet CSV reports and environment files when the documentation site is built.',
  );
  lines.push('');
  pushRunningSuite(lines);

  return `${lines.join('\n')}\n`;
}

/** Renders a full contributor benchmark report page (summary, raw tables, wire counts, environment, and run steps). */
export function renderFullVersionMarkdown(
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

  pushBenchmarkIntro(lines);

  if (isLatest) {
    lines.push(`Showing results for **${report.version}** ([permalink](./${report.version}.html)).`);
    lines.push('');
  } else {
    const target = latestVersion ? ` (${latestVersion})` : '';
    lines.push(`Viewing archived results for **${report.version}**. See [the latest benchmarks](./)${target}.`);
    lines.push('');
  }

  pushSummarySections(lines, report);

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

  pushRunningSuite(lines);

  return `${lines.join('\n')}\n`;
}
