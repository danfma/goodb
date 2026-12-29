import { fileURLToPath } from 'node:url';
import { listVersions, readRawVersion, selectLatestVersion } from './reader.mjs';
import { renderVersionMarkdown } from './render.mjs';
import { summarizeVersion } from './summary.mjs';

export default {
  paths() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const versions = listVersions(docsDir);
    const rawByVersion = new Map(versions.map((version) => [version, readRawVersion(docsDir, version)]));
    const latestVersion = selectLatestVersion(versions, (version) => rawByVersion.get(version).isTrial);

    return versions.map((version) => {
      const raw = rawByVersion.get(version);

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
