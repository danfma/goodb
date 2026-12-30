import { fileURLToPath } from 'node:url';
import { loadVersionReport } from '../../benchmark-reports/loader.mjs';
import { discoverVersions } from '../../benchmark-reports/reader.mjs';
import { renderFullVersionMarkdown } from './full-render.mjs';

/** Generates full per-version contributor benchmark pages under `/contributing/benchmarks/`. */
export function buildFullBenchmarkPaths(docsDir) {
  const { versions, latestVersion } = discoverVersions(docsDir);

  return versions.map((version) => {
    const report = loadVersionReport(docsDir, version);

    return {
      params: { version },
      content: renderFullVersionMarkdown(report, versions, {
        isLatest: version === latestVersion,
        latestVersion,
        includeHeading: true,
      }),
    };
  });
}

export default {
  paths() {
    return buildFullBenchmarkPaths(fileURLToPath(new URL('../..', import.meta.url)));
  },
};
