import { fileURLToPath } from 'node:url';
import { readDescriptors } from './descriptors.mjs';
import { readExamples, renderDiagnosticPage } from './examples.mjs';

export default {
  paths() {
    const docsDir = fileURLToPath(new URL('..', import.meta.url));
    const repositoryRoot = fileURLToPath(new URL('../..', import.meta.url));
    const descriptors = readDescriptors(repositoryRoot);
    const { examples, errors } = readExamples(docsDir);

    if (errors.length > 0) {
      throw new Error(errors.map((e) => e.message).join('\n'));
    }

    return descriptors.map((descriptor) => ({
      params: { id: descriptor.id },
      content: renderDiagnosticPage(descriptor, examples.get(descriptor.id) ?? null),
    }));
  },
};
