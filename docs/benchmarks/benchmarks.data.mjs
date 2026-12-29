import { fileURLToPath } from 'node:url';
import { listVersions, readVersion } from './results.mjs';

export default {
  load() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const versions = listVersions(docsDir);

    if (versions.length === 0) {
      return { latest: null, versions: [], olderVersions: [] };
    }

    const latest = readVersion(docsDir, versions[0]);

    if (latest.errors.length > 0) {
      throw new Error(latest.errors.map((e) => e.message).join('\n'));
    }

    return {
      latest,
      versions,
      olderVersions: versions.slice(1),
    };
  },
};
