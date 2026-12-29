import { fileURLToPath } from 'node:url';
import { readDescriptors } from './descriptors.mjs';

export default {
  load() {
    const repositoryRoot = fileURLToPath(new URL('../..', import.meta.url));

    return readDescriptors(repositoryRoot).map((d) => ({
      id: d.id,
      title: d.title,
      severity: d.severity,
    }));
  },
};
