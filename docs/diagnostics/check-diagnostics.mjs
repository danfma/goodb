// Run by `npm run check`: fails if any ORM diagnostic descriptor has no example and is not in
// `docs/diagnostics/missing-examples.txt`, or if any example file is malformed.
import { fileURLToPath } from 'node:url';
import { checkDiagnostics } from './examples.mjs';

const docsDir = fileURLToPath(new URL('..', import.meta.url));
const repositoryRoot = fileURLToPath(new URL('../..', import.meta.url));
const { descriptors, examples, missing, errors } = checkDiagnostics(repositoryRoot, docsDir);

const annotate = process.env.GITHUB_ACTIONS === 'true';

for (const { file, message } of errors) {
  console.error(annotate ? `::error file=${file}::${message}` : `error: ${message}`);
}

console.log(
  `${descriptors.length} diagnostics, ${examples.size} with examples, ${missing.size} pending, ${errors.length} errors`,
);

process.exitCode = errors.length === 0 ? 0 : 1;
