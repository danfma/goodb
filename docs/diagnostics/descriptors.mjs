// Reads the ORM diagnostic descriptors directly from the C# sources of Goodb.Language so the
// documentation site never duplicates a diagnostic id, title, severity, or message format by hand.
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

const DESCRIPTOR_PATTERN =
  /public\s+static\s+readonly\s+DiagnosticDescriptor\s+(\w+)\s*=\s*new\s*\(/g;

/**
 * Reads all `ORM...` descriptors declared in `src/Goodb.Language/Diagnostics/`, grouped by id
 * and sorted ascending.
 */
export function readDescriptors(repositoryRoot) {
  const diagnosticsDir = join(repositoryRoot, 'src/Goodb.Language/Diagnostics');
  const constants = readSharedConstants(repositoryRoot, diagnosticsDir);
  const helpLinkBase = constants.get('HelpLinkBase');

  if (!helpLinkBase) {
    throw new Error('Could not find DiagnosticDescriptor.HelpLinkBase in src/Goodb.Language/Diagnostics');
  }

  const files = readdirSync(diagnosticsDir)
    .filter((file) => file.endsWith('.cs'))
    .sort();

  const byId = new Map();

  for (const file of files) {
    const source = readFileSync(join(diagnosticsDir, file), 'utf8').replaceAll('\r\n', '\n');
    const localConstants = new Map([...constants, ...readStringConstants(source)]);

    for (const match of source.matchAll(DESCRIPTOR_PATTERN)) {
      const field = match[1];
      const argsStart = match.index + match[0].length;
      const argsEnd = findClosingParen(source, argsStart);
      const argsText = source.slice(argsStart, argsEnd);
      const args = parseNamedArguments(argsText, localConstants, `${file}:${field}`);

      const id = args.get('id');
      if (!id || !id.startsWith('ORM')) {
        continue;
      }

      const variant = {
        field,
        id,
        title: requireArg(args, 'title', file, field),
        messageFormat: requireArg(args, 'messageFormat', file, field),
        category: requireArg(args, 'category', file, field),
        severity: requireArg(args, 'defaultSeverity', file, field),
        description: args.get('description') ?? null,
        summary: readXmlSummaryBefore(source, match.index),
        helpLinkUri: args.get('helpLinkUri') ?? `${helpLinkBase}${id}`,
      };

      const existing = byId.get(id);
      if (existing) {
        existing.variants.push(variant);
      } else {
        byId.set(id, {
          id,
          title: variant.title,
          severity: variant.severity,
          category: variant.category,
          helpLinkUri: variant.helpLinkUri,
          variants: [variant],
        });
      }
    }
  }

  return [...byId.values()].sort((a, b) => a.id.localeCompare(b.id));
}

function readSharedConstants(repositoryRoot, diagnosticsDir) {
  const constants = new Map();
  const emitHelpersPath = join(repositoryRoot, 'src/Goodb.Language/Emit/EmitHelpers.cs');
  const emitHelpers = readFileSync(emitHelpersPath, 'utf8').replaceAll('\r\n', '\n');

  for (const [name, value] of readStringConstants(emitHelpers)) {
    constants.set(`TypeMap.${name}`, value);
  }

  const descriptorFile = join(diagnosticsDir, 'DiagnosticDescriptor.cs');
  const descriptorSource = readFileSync(descriptorFile, 'utf8').replaceAll('\r\n', '\n');

  for (const [name, value] of readStringConstants(descriptorSource)) {
    constants.set(name, value);
    constants.set(`DiagnosticDescriptor.${name}`, value);
  }

  // The partial files of the list use the constants that DiagnosticDescriptors.cs declares.
  const listFile = join(diagnosticsDir, 'DiagnosticDescriptors.cs');
  const listSource = readFileSync(listFile, 'utf8').replaceAll('\r\n', '\n');

  for (const [name, value] of readStringConstants(listSource)) {
    constants.set(name, value);
  }

  return constants;
}

function readStringConstants(source) {
  const constants = new Map();
  const pattern = /\b(?:public|private|internal)\s+const\s+string\s+(\w+)\s*=\s*/g;

  for (const match of source.matchAll(pattern)) {
    const name = match[1];
    const start = match.index + match[0].length;
    const end = findStatementEnd(source, start);
    const expr = source.slice(start, end);
    const value = evaluateStringExpression(expr, constants, `const ${name}`);

    if (value !== null) {
      constants.set(name, value);
    }
  }

  return constants;
}

function findStatementEnd(source, start) {
  let i = start;

  while (i < source.length) {
    const skipped = skipCommentOrString(source, i);
    if (skipped > i) {
      i = skipped;
      continue;
    }

    if (source[i] === ';') {
      return i;
    }

    i += 1;
  }

  throw new Error(`Unterminated constant declaration near offset ${start}`);
}

function findClosingParen(source, start) {
  let depth = 1;
  let i = start;

  while (i < source.length && depth > 0) {
    const skipped = skipCommentOrString(source, i);
    if (skipped > i) {
      i = skipped;
      continue;
    }

    if (source[i] === '(') {
      depth += 1;
    } else if (source[i] === ')') {
      depth -= 1;
      if (depth === 0) {
        return i;
      }
    }

    i += 1;
  }

  throw new Error(`Unterminated descriptor call near offset ${start}`);
}

function skipCommentOrString(source, index) {
  const ch = source[index];
  const next = source[index + 1];

  if (ch === '/' && next === '/') {
    const nl = source.indexOf('\n', index + 2);
    return nl === -1 ? source.length : nl + 1;
  }

  if (ch === '/' && next === '*') {
    const end = source.indexOf('*/', index + 2);
    return end === -1 ? source.length : end + 2;
  }

  if (ch === '@' && next === '"') {
    let i = index + 2;
    while (i < source.length) {
      if (source[i] === '"') {
        if (source[i + 1] === '"') {
          i += 2;
          continue;
        }
        return i + 1;
      }
      i += 1;
    }
    return source.length;
  }

  if (ch === '"') {
    let i = index + 1;
    while (i < source.length) {
      if (source[i] === '\\') {
        i += 2;
        continue;
      }
      if (source[i] === '"') {
        return i + 1;
      }
      i += 1;
    }
    return source.length;
  }

  return index;
}

function parseNamedArguments(argsText, constants, context) {
  const entries = splitTopLevelArgs(argsText);
  const args = new Map();

  for (const entry of entries) {
    const trimmed = stripComments(entry).trim();
    if (!trimmed) {
      continue;
    }

    const colon = trimmed.indexOf(':');
    if (colon === -1) {
      throw new Error(`${context}: expected named argument, got "${trimmed}"`);
    }

    const name = trimmed.slice(0, colon).trim();
    const expr = trimmed.slice(colon + 1).trim();

    if (name === 'defaultSeverity') {
      const sev = expr.replace(/^DiagnosticSeverity\./, '').trim();
      args.set(name, sev);
    } else if (name === 'isEnabledByDefault') {
      args.set(name, expr === 'true');
    } else if (expr === 'null') {
      args.set(name, null);
    } else {
      const value = evaluateStringExpression(expr, constants, `${context}.${name}`);
      if (value === null) {
        throw new Error(`${context}.${name}: could not evaluate expression "${expr}"`);
      }
      args.set(name, value);
    }
  }

  return args;
}

function splitTopLevelArgs(text) {
  const parts = [];
  let start = 0;
  let depth = 0;
  let i = 0;

  while (i < text.length) {
    const skipped = skipCommentOrString(text, i);
    if (skipped > i) {
      i = skipped;
      continue;
    }

    const ch = text[i];
    if (ch === '(' || ch === '[' || ch === '{') {
      depth += 1;
    } else if (ch === ')' || ch === ']' || ch === '}') {
      depth -= 1;
    } else if (ch === ',' && depth === 0) {
      parts.push(text.slice(start, i));
      start = i + 1;
    }

    i += 1;
  }

  parts.push(text.slice(start));
  return parts;
}

function stripComments(text) {
  let out = '';
  let i = 0;

  while (i < text.length) {
    if (text[i] === '/' && text[i + 1] === '/') {
      const nl = text.indexOf('\n', i + 2);
      i = nl === -1 ? text.length : nl + 1;
      continue;
    }

    if (text[i] === '/' && text[i + 1] === '*') {
      const end = text.indexOf('*/', i + 2);
      i = end === -1 ? text.length : end + 2;
      continue;
    }

    const skipped = skipCommentOrString(text, i);
    if (skipped > i) {
      out += text.slice(i, skipped);
      i = skipped;
      continue;
    }

    out += text[i];
    i += 1;
  }

  return out;
}

function evaluateStringExpression(expr, constants, context) {
  const parts = splitPlus(expr);
  let result = '';

  for (const rawPart of parts) {
    const part = stripComments(rawPart).trim();
    if (!part) {
      return null;
    }

    if (part.startsWith('@"')) {
      result += decodeVerbatimString(part);
    } else if (part.startsWith('"')) {
      result += decodeRegularString(part, context);
    } else if (constants.has(part)) {
      result += constants.get(part);
    } else {
      return null;
    }
  }

  return result;
}

function splitPlus(text) {
  const parts = [];
  let start = 0;
  let i = 0;

  while (i < text.length) {
    const skipped = skipCommentOrString(text, i);
    if (skipped > i) {
      i = skipped;
      continue;
    }

    if (text[i] === '+') {
      parts.push(text.slice(start, i));
      start = i + 1;
    }

    i += 1;
  }

  parts.push(text.slice(start));
  return parts;
}

function decodeVerbatimString(token) {
  return token.slice(2, -1).replaceAll('""', '"');
}

function decodeRegularString(token, context) {
  let out = '';
  let i = 1;
  const end = token.length - 1;

  while (i < end) {
    if (token[i] !== '\\') {
      out += token[i];
      i += 1;
      continue;
    }

    const esc = token[i + 1];
    switch (esc) {
      case '"':
        out += '"';
        i += 2;
        break;
      case '\\':
        out += '\\';
        i += 2;
        break;
      case 'n':
        out += '\n';
        i += 2;
        break;
      case 'r':
        out += '\r';
        i += 2;
        break;
      case 't':
        out += '\t';
        i += 2;
        break;
      case '0':
        out += '\0';
        i += 2;
        break;
      case 'u': {
        const hex = token.slice(i + 2, i + 6);
        out += String.fromCharCode(Number.parseInt(hex, 16));
        i += 6;
        break;
      }
      default:
        throw new Error(`${context}: unsupported escape \\${esc} in string literal`);
    }
  }

  return out;
}

function readXmlSummaryBefore(source, declarationIndex) {
  const before = source.slice(0, declarationIndex);
  const lines = before.split('\n');
  const docLines = [];

  for (let i = lines.length - 2; i >= 0; i -= 1) {
    const trimmed = lines[i].trim();
    if (trimmed.startsWith('///')) {
      docLines.unshift(trimmed.slice(3).trim());
    } else if (trimmed === '') {
      if (docLines.length > 0) {
        break;
      }
    } else {
      break;
    }
  }

  if (docLines.length === 0) {
    return null;
  }

  const xml = docLines.join(' ');
  const summaryMatch = xml.match(/<summary>(.*?)<\/summary>/s);
  if (!summaryMatch) {
    return null;
  }

  return cleanXmlSummary(summaryMatch[1]);
}

function cleanXmlSummary(raw) {
  const cleaned = raw
    .replace(/<c>(.*?)<\/c>/g, '`$1`')
    .replace(/<see\s+cref="([^"]+)"\s*\/>/g, '`$1`')
    .replace(/<[^>]+>/g, '')
    .replaceAll('&lt;', '<')
    .replaceAll('&gt;', '>')
    .replaceAll('&amp;', '&')
    .replaceAll('&quot;', '"')
    .replace(/\s+/g, ' ')
    .replace(/^ORM\d+\s*[—–-]\s*/, '')
    .replace(/\s*\(\d{3}(?:,\s*\d{3})*\)\.?$/, '.')
    .trim();

  return cleaned.length > 0 && cleaned[0] >= 'a' && cleaned[0] <= 'z'
    ? cleaned[0].toUpperCase() + cleaned.slice(1)
    : cleaned;
}

function requireArg(args, name, file, field) {
  const value = args.get(name);
  if (typeof value !== 'string' || value.length === 0) {
    throw new Error(`${file}:${field}: missing required argument "${name}"`);
  }
  return value;
}
