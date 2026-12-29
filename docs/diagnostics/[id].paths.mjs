import { fileURLToPath } from 'node:url';
import { readDescriptors } from './descriptors.mjs';
import { readExamples, renderDiagnosticPage } from './examples.mjs';

export default {
  paths() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const repositoryRoot = fileURLToPath(new URL('../..', import.meta.url));
    const descriptors = readDescriptors(repositoryRoot);
    const { examples } = readExamples(docsDir);

    return descriptors.map((descriptor) => ({
      params: { id: descriptor.id },
      content: renderDiagnosticPage(descriptor, examples.get(descriptor.id) ?? null),
    }));
  },
};
