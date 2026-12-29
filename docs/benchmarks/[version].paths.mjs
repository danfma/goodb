import { fileURLToPath } from 'node:url';
import { listVersions, readVersion, renderVersionMarkdown } from './results.mjs';

export default {
  paths() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const versions = listVersions(docsDir);

    return versions.map((version, index) => {
      const data = readVersion(docsDir, version);

      if (data.errors.length > 0) {
        throw new Error(data.errors.map((e) => e.message).join('\n'));
      }

      return {
        params: { version },
        content: renderVersionMarkdown(data, versions, { isLatest: index === 0 }),
      };
    });
  },
};
