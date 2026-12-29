// Run by `npm run check`: validates any committed benchmark result folders under `docs/benchmarks/results/`.
import { fileURLToPath } from 'node:url';
import { checkBenchmarks } from './reader.mjs';
import { validateVersionReport } from './summary.mjs';

const docsDir = fileURLToPath(new URL('..', import.meta.url));
const { versions, loaded, errors } = checkBenchmarks(docsDir);
const allErrors = [...errors];

for (const raw of loaded) {
  allErrors.push(...validateVersionReport(raw));
}

const annotate = process.env.GITHUB_ACTIONS === 'true';

for (const { file, message } of allErrors) {
  console.error(annotate ? `::error file=${file}::${message}` : `error: ${message}`);
}

console.log(`${versions.length} benchmark result version(s), ${allErrors.length} errors`);
process.exitCode = allErrors.length === 0 ? 0 : 1;
