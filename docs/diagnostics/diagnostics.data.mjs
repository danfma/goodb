import { fileURLToPath } from 'node:url';
import { readDescriptors } from './descriptors.mjs';
import { readExamples } from './examples.mjs';

export default {
  load() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const repositoryRoot = fileURLToPath(new URL('../..', import.meta.url));
    const descriptors = readDescriptors(repositoryRoot);
    const { examples } = readExamples(docsDir);

    return descriptors.map((d) => ({
      id: d.id,
      title: d.title,
      severity: d.severity,
      hasExample: examples.has(d.id),
    }));
  },
};
