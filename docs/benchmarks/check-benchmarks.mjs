// Run by `npm run check`: validates any committed benchmark result folders under `docs/benchmarks/results/`.
import { fileURLToPath } from 'node:url';
import { checkBenchmarks } from './results.mjs';

const docsDir = fileURLToPath(new URL('..', import.meta.url));
const { versions, errors } = checkBenchmarks(docsDir);
const annotate = process.env.GITHUB_ACTIONS === 'true';

for (const { file, message } of errors) {
  console.error(annotate ? `::error file=${file}::${message}` : `error: ${message}`);
}

console.log(`${versions.length} benchmark result version(s), ${errors.length} errors`);
process.exitCode = errors.length === 0 ? 0 : 1;
