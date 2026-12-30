// Use Goodb benchmark summary renderer (`docs/benchmarks/index.md`):
// shows only the summary tables and cold-start table for developers choosing an ORM,
// linking out to Contribute for raw tables, environment details, and run commands.
import { pushBenchmarkIntro, pushSummarySections } from '../benchmark-reports/markdown.mjs';

/** Renders the user-facing empty state (no contributor commands or repository paths). */
export function renderSummaryEmptyMarkdown({ includeHeading = true, rawHref = '../contributing/benchmarks/' } = {}) {
  const lines = [];

  if (includeHeading) {
    lines.push('# Benchmarks');
    lines.push('');
  }

  pushBenchmarkIntro(lines);
  lines.push('## No published measurements yet');
  lines.push('');
  lines.push(
    `Published measurements will appear here after the first benchmark run is recorded. See [Benchmarks in Contribute](${rawHref}) for how the suite runs and where the full raw tables live.`,
  );
  lines.push('');

  return `${lines.join('\n')}\n`;
}

/** Renders the user-facing summary page (summary tables and cold start, linking out to raw tables). */
export function renderSummaryMarkdown(report, { includeHeading = true, rawHref = '../contributing/benchmarks/' } = {}) {
  const lines = [];

  if (includeHeading) {
    lines.push('# Benchmarks');
    lines.push('');
  }

  if (report.isTrial) {
    lines.push(
      `> **Trial run:** Results for \`${report.version}\` are from a short trial run used to verify the pipeline, not an official measurement.`,
    );
    lines.push('');
  }

  pushBenchmarkIntro(lines);
  lines.push(
    `Showing summary results for **${report.version}**. For all variants, wire counts, machine details, and previous versions, see [detailed tables in Contribute](${rawHref}${report.version}.html).`,
  );
  lines.push('');

  pushSummarySections(lines, report, { noisyHref: `${rawHref}${report.version}.html#noisy-rows` });

  return `${lines.join('\n')}\n`;
}
