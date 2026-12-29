import { fileURLToPath } from 'node:url';
import { discoverVersions, readRawVersion } from './reader.mjs';
import { renderEmptyMarkdown, renderMarkdownToHtml, renderVersionMarkdown } from './render.mjs';
import { summarizeVersion } from './summary.mjs';

export default {
  load() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const { versions, latestVersion } = discoverVersions(docsDir);

    if (versions.length === 0) {
      return {
        bodyHtml: renderMarkdownToHtml(renderEmptyMarkdown({ includeHeading: false })),
      };
    }

    const latestRaw = readRawVersion(docsDir, latestVersion);

    if (latestRaw.errors.length > 0) {
      throw new Error(latestRaw.errors.map((e) => e.message).join('\n'));
    }

    const report = summarizeVersion(latestRaw);
    const bodyMarkdown = renderVersionMarkdown(report, versions, {
      isLatest: true,
      latestVersion,
      includeHeading: false,
    });

    return {
      bodyHtml: renderMarkdownToHtml(bodyMarkdown),
    };
  },
};
