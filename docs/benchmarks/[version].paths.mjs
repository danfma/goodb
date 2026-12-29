import { fileURLToPath } from 'node:url';
import { discoverVersions, readRawVersion } from './reader.mjs';
import { renderVersionMarkdown } from './render.mjs';
import { summarizeVersion } from './summary.mjs';

export default {
  paths() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const { versions, latestVersion } = discoverVersions(docsDir);

    return versions.map((version) => {
      const raw = readRawVersion(docsDir, version);

      if (raw.errors.length > 0) {
        throw new Error(raw.errors.map((e) => e.message).join('\n'));
      }

      const report = summarizeVersion(raw);

      return {
        params: { version },
        content: renderVersionMarkdown(report, versions, {
          isLatest: version === latestVersion,
          latestVersion,
          includeHeading: true,
        }),
      };
    });
  },
};
