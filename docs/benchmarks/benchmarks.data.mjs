import { fileURLToPath } from 'node:url';
import { createLatestBenchmarkLoader } from '../benchmark-reports/loader.mjs';
import { renderSummaryEmptyMarkdown, renderSummaryMarkdown } from './summary-render.mjs';

export default createLatestBenchmarkLoader({
  docsDir: fileURLToPath(new URL('..', import.meta.url)),
  renderEmpty: () => renderSummaryEmptyMarkdown({ includeHeading: false }),
  renderReport: (report) => renderSummaryMarkdown(report, { includeHeading: false }),
});
