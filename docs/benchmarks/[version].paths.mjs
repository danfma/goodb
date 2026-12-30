import { fileURLToPath } from 'node:url';
import { discoverVersions } from '../benchmark-reports/reader.mjs';

/** Generates redirect stubs for old `/benchmarks/<version>.html` permalinks. */
export function buildBenchmarkRedirectPaths(docsDir) {
  const { versions } = discoverVersions(docsDir);

  return versions.map((version) => {
    const target = `../contributing/benchmarks/${version}.html`;

    return {
      params: { version },
      content: [
        '<script setup>',
        "import { onMounted } from 'vue';",
        "import { redirectToPage } from '../.vitepress/redirect.mjs';",
        '',
        `onMounted(() => redirectToPage(${JSON.stringify(target)}));`,
        '</script>',
        '',
        `# Benchmarks — ${version}`,
        '',
        `Full per-version benchmark tables moved to [Contribute: Benchmarks — ${version}](${target}).`,
        '',
      ].join('\n'),
    };
  });
}

export default {
  paths() {
    return buildBenchmarkRedirectPaths(fileURLToPath(new URL('..', import.meta.url)));
  },
};
