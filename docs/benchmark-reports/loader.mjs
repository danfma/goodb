// Disk loading, validation, and Markdown-to-HTML rendering for VitePress benchmark data and path loaders.
import MarkdownIt from 'markdown-it';
import { githubAnchor } from '../markdown/pages.mjs';
import { discoverVersions, readRawVersion } from './reader.mjs';
import { summarizeVersion } from './summary.mjs';

const markdown = createMarkdownRenderer();

function createMarkdownRenderer() {
  const md = new MarkdownIt({ html: true });
  const defaultHeadingOpen =
    md.renderer.rules.heading_open ?? ((tokens, idx, options, _env, self) => self.renderToken(tokens, idx, options));

  md.renderer.rules.heading_open = (tokens, idx, options, env, self) => {
    const inline = tokens[idx + 1];
    const title = inline?.children?.map((child) => child.content).join('') ?? '';

    if (title) {
      const counts = env.slugCounts ?? (env.slugCounts = new Map());
      const base = githubAnchor(title);
      const seen = counts.get(base) ?? 0;
      counts.set(base, seen + 1);
      tokens[idx].attrSet('id', seen === 0 ? base : `${base}-${seen}`);
    }

    return defaultHeadingOpen(tokens, idx, options, env, self);
  };

  return md;
}

/** Renders Markdown to HTML with GitHub-compatible heading anchors matching VitePress. */
export function renderMarkdownToHtml(source) {
  return markdown.render(source, {});
}

/** Reads, validates, and summarizes a single benchmark version directory, throwing on parse errors. */
export function loadVersionReport(docsDir, version) {
  const raw = readRawVersion(docsDir, version);

  if (raw.errors.length > 0) {
    throw new Error(raw.errors.map((e) => e.message).join('\n'));
  }

  return summarizeVersion(raw);
}

/**
 * Factory for VitePress `.data.mjs` loaders that discover and render the latest benchmark report
 * (or the empty state when no version folder exists under `docs/benchmarks/results/`).
 */
export function createLatestBenchmarkLoader({ docsDir, renderEmpty, renderReport }) {
  return {
    load() {
      const { versions, latestVersion } = discoverVersions(docsDir);

      if (versions.length === 0) {
        return { bodyHtml: renderMarkdownToHtml(renderEmpty()) };
      }

      const report = loadVersionReport(docsDir, latestVersion);

      return { bodyHtml: renderMarkdownToHtml(renderReport(report, versions, latestVersion)) };
    },
  };
}
