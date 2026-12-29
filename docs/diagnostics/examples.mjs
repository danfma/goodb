// Reads diagnostic example files (`docs/diagnostics/examples/ORM*.md`) and the pending list
// (`docs/diagnostics/missing-examples.txt`), checks coverage against the C# descriptors, and
// renders each diagnostic page's Markdown at site build time.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import MarkdownIt from 'markdown-it';
import { readDescriptors } from './descriptors.mjs';

export const EXAMPLES_DIR = 'diagnostics/examples';
export const MISSING_FILE = 'diagnostics/missing-examples.txt';

const parser = new MarkdownIt({ html: true });

/** Parses one example file into its settings, explanation, example blocks, and fix blocks. */
export function parseExample(markdown, label = 'example') {
  const normalized = markdown.replaceAll('\r\n', '\n');
  const { settings, body } = stripFrontmatter(normalized);

  const exampleHeading = /^## Example\s*$/m.exec(body);
  const fixHeading = /^## Fix\s*$/m.exec(body);

  if (!exampleHeading) {
    return { error: `${label}: missing "## Example" section` };
  }

  if (!fixHeading) {
    return { error: `${label}: missing "## Fix" section` };
  }

  if (fixHeading.index < exampleHeading.index) {
    return { error: `${label}: "## Fix" must come after "## Example"` };
  }

  const when = body.slice(0, exampleHeading.index).trim();
  const exampleText = body
    .slice(exampleHeading.index + exampleHeading[0].length, fixHeading.index)
    .trim();
  const fixText = body.slice(fixHeading.index + fixHeading[0].length).trim();

  if (!when) {
    return { error: `${label}: missing explanation of when the diagnostic happens` };
  }

  const exampleBlocks = extractCodeBlocks(exampleText);
  if (exampleBlocks.length === 0) {
    return { error: `${label}: "## Example" must contain at least one fenced code block` };
  }

  const fixBlocks = extractCodeBlocks(fixText);
  if (fixBlocks.length === 0) {
    return { error: `${label}: "## Fix" must contain at least one fenced code block` };
  }

  return {
    settings,
    when,
    exampleText,
    fixText,
    exampleBlocks,
    fixBlocks,
  };
}

/** Reads the list of diagnostic IDs whose examples are tracked for a follow-up issue. */
export function readMissingExamples(docsDir) {
  const filePath = join(docsDir, MISSING_FILE);
  if (!existsSync(filePath)) {
    return { ids: [], duplicates: [] };
  }

  const seen = new Set();
  const ids = [];
  const duplicates = [];

  for (const rawLine of readFileSync(filePath, 'utf8').replaceAll('\r\n', '\n').split('\n')) {
    const line = rawLine.replace(/#.*$/, '').trim();
    if (!line) {
      continue;
    }

    if (seen.has(line)) {
      duplicates.push(line);
    } else {
      seen.add(line);
      ids.push(line);
    }
  }

  return { ids, duplicates };
}

/** Reads all example files under `docs/diagnostics/examples/`. */
export function readExamples(docsDir) {
  const dir = join(docsDir, EXAMPLES_DIR);
  const examples = new Map();
  const invalidIds = new Set();
  const errors = [];

  if (!existsSync(dir)) {
    return { examples, invalidIds, errors };
  }

  for (const entry of readdirSync(dir).sort()) {
    if (!entry.endsWith('.md')) {
      continue;
    }

    const id = entry.slice(0, -'.md'.length);
    const relative = `docs/${EXAMPLES_DIR}/${entry}`;
    const parsed = parseExample(readFileSync(join(dir, entry), 'utf8'), relative);

    if (parsed.error) {
      invalidIds.add(id);
      errors.push({ file: relative, message: parsed.error });
    } else {
      examples.set(id, parsed);
    }
  }

  return { examples, invalidIds, errors };
}

/**
 * Checks that every ORM descriptor has an example or is listed in `missing-examples.txt`,
 * with no stale or unknown entries and valid example structure.
 */
export function checkDiagnostics(repositoryRoot, docsDir) {
  const descriptors = readDescriptors(repositoryRoot);
  const declared = new Map(descriptors.map((d) => [d.id, d]));
  const { examples, invalidIds, errors } = readExamples(docsDir);
  const { ids: missingIds, duplicates } = readMissingExamples(docsDir);
  const missing = new Set(missingIds);
  const missingFile = `docs/${MISSING_FILE}`;

  for (const duplicate of duplicates) {
    errors.push({
      file: missingFile,
      message: `${duplicate} is listed more than once in ${missingFile}`,
    });
  }

  for (const id of [...examples.keys(), ...invalidIds]) {
    if (!declared.has(id)) {
      errors.push({
        file: `docs/${EXAMPLES_DIR}/${id}.md`,
        message: `docs/${EXAMPLES_DIR}/${id}.md does not match any declared ORM descriptor`,
      });
    }
  }

  for (const id of missingIds) {
    if (!declared.has(id)) {
      errors.push({
        file: missingFile,
        message: `${missingFile} lists ${id}, which does not match any declared ORM descriptor`,
      });
    } else if (examples.has(id) || invalidIds.has(id)) {
      errors.push({
        file: missingFile,
        message: `${missingFile} lists ${id}, which already has docs/${EXAMPLES_DIR}/${id}.md; remove it from ${MISSING_FILE}`,
      });
    }
  }

  for (const descriptor of descriptors) {
    if (!examples.has(descriptor.id) && !invalidIds.has(descriptor.id) && !missing.has(descriptor.id)) {
      errors.push({
        file: 'src/Goodb.Language/Diagnostics',
        message: `${descriptor.id} (${descriptor.title}) has no example: add docs/${EXAMPLES_DIR}/${descriptor.id}.md`,
      });
    }
  }

  return {
    descriptors,
    examples,
    missing,
    errors,
  };
}

/** Renders the VitePress Markdown page for one diagnostic ID. */
export function renderDiagnosticPage(descriptor, example) {
  const title = escapeHeading(descriptor.title);
  const lines = [`# ${descriptor.id}: ${title}`, '', `**Severity:** ${descriptor.severity}`, ''];

  lines.push('## Message', '');
  lines.push(...renderMessages(descriptor));
  lines.push('');

  lines.push('## When it happens', '');
  if (example) {
    lines.push(example.when, '');
    lines.push('## Example', '');
    lines.push(formatCodeSection(example.exampleText), '');
    lines.push('## Fix', '');
    lines.push(formatCodeSection(example.fixText), '');
  } else {
    const fallback = fallbackExplanation(descriptor);
    lines.push(fallback, '');
    lines.push(
      'An example for this diagnostic has not been written yet. See the [diagnostics index](./index.md) for other codes.',
      '',
    );
  }

  return lines.join('\n');
}

function renderMessages(descriptor) {
  const seen = new Set();
  const unique = [];

  for (const variant of descriptor.variants) {
    if (seen.has(variant.messageFormat)) {
      continue;
    }
    seen.add(variant.messageFormat);
    unique.push(variant);
  }

  const multipleTitles = new Set(unique.map((v) => v.title)).size > 1;
  const out = [];

  for (const variant of unique) {
    if (multipleTitles) {
      out.push(`**${escapeAngleBracketsOutsideCode(variant.title)}**`, '');
    }
    out.push('```text', unescapeFormatBraces(variant.messageFormat), '```', '');
  }

  while (out.length > 0 && out[out.length - 1] === '') {
    out.pop();
  }

  return out;
}

function unescapeFormatBraces(messageFormat) {
  return messageFormat.replaceAll('{{', '{').replaceAll('}}', '}');
}

function fallbackExplanation(descriptor) {
  const descriptions = descriptor.variants
    .map((v) => v.description ?? v.summary)
    .filter((text) => Boolean(text))
    .map(escapeAngleBracketsOutsideCode);

  const unique = [...new Set(descriptions)];
  if (unique.length === 0) {
    return `${escapeAngleBracketsOutsideCode(descriptor.title)}.`;
  }

  return unique.join('\n\n');
}

function escapeAngleBracketsOutsideCode(text) {
  return replaceOutsideCode(text, (segment) => segment.replaceAll('<', '&lt;').replaceAll('>', '&gt;'));
}

// VitePress takes the title of a page from the source of its heading, and keeps an entity as written:
// `&lt;` would be text in the title of the tab. A backslash is not kept.
function escapeHeading(text) {
  return replaceOutsideCode(text, (segment) => segment.replaceAll('<', '\\<'));
}

function replaceOutsideCode(text, replace) {
  return text
    .split(/(`[^`]*`)/g)
    .map((segment, index) => (index % 2 === 1 ? segment : replace(segment)))
    .join('');
}

function formatCodeSection(sectionText) {
  // Rewrite fences with an explicit path (`goql schema/a.goql`) so VitePress highlights `goql`
  // cleanly and shows the file path above the block.
  const lines = sectionText.split('\n');
  const out = [];
  let inFence = false;
  let fenceChar = '';
  let fenceLen = 0;

  for (const line of lines) {
    if (!inFence) {
      const open = line.match(/^(`{3,}|~{3,})([^\s]+)(?:\s+(.+))?$/);
      if (open) {
        inFence = true;
        fenceChar = open[1][0];
        fenceLen = open[1].length;
        const lang = open[2];
        const file = open[3]?.trim();

        if (file) {
          out.push(`**\`${file}\`**`, '');
        }
        out.push(`${open[1]}${lang}`);
        continue;
      }
    } else if (new RegExp(`^${fenceChar}{${fenceLen},}\\s*$`).test(line)) {
      inFence = false;
    }

    out.push(line);
  }

  return out.join('\n');
}

function stripFrontmatter(text) {
  if (!text.startsWith('---\n')) {
    return { settings: {}, body: text };
  }

  const end = text.indexOf('\n---\n', 4);
  if (end === -1) {
    return { settings: {}, body: text };
  }

  const settings = {};
  for (const line of text.slice(4, end).split('\n')) {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) {
      continue;
    }
    const colon = trimmed.indexOf(':');
    if (colon !== -1) {
      settings[trimmed.slice(0, colon).trim()] = trimmed.slice(colon + 1).trim();
    }
  }

  return { settings, body: text.slice(end + 5) };
}

function extractCodeBlocks(markdown) {
  return parser
    .parse(markdown, {})
    .filter((token) => token.type === 'fence')
    .map((token) => {
      const info = token.info.trim();
      const space = info.search(/\s/);
      const language = space === -1 ? info : info.slice(0, space);
      const filename = space === -1 ? null : info.slice(space + 1).trim();

      return { language, filename, content: token.content };
    });
}
