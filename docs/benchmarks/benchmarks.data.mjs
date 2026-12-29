import { fileURLToPath } from 'node:url';
import { listVersions, readRawVersion, selectLatestVersion } from './reader.mjs';
import { renderEmptyMarkdown, renderMarkdownToHtml, renderVersionMarkdown } from './render.mjs';
import { summarizeVersion } from './summary.mjs';

export default {
  load() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const versions = listVersions(docsDir);

    if (versions.length === 0) {
      return {
        bodyHtml: renderMarkdownToHtml(renderEmptyMarkdown({ includeHeading: false })),
      };
    }

    const rawByVersion = new Map(versions.map((version) => [version, readRawVersion(docsDir, version)]));
    const latestVersion = selectLatestVersion(versions, (version) => rawByVersion.get(version).isTrial);
    const latestRaw = rawByVersion.get(latestVersion);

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
