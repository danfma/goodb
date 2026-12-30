import { fileURLToPath } from 'node:url';
import { createLatestBenchmarkLoader } from '../../benchmark-reports/loader.mjs';
import { renderContributeEmptyMarkdown, renderFullVersionMarkdown } from './full-render.mjs';

export default createLatestBenchmarkLoader({
  docsDir: fileURLToPath(new URL('../..', import.meta.url)),
  renderEmpty: () => renderContributeEmptyMarkdown({ includeHeading: false }),
  renderReport: (report, versions, latestVersion) =>
    renderFullVersionMarkdown(report, versions, { isLatest: true, latestVersion, includeHeading: false }),
});
