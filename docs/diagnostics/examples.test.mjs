import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { checkDiagnostics, parseExample, renderDiagnosticPage } from './examples.mjs';

function makeFixtureRepo(descriptorSource, examples = {}, missing = '') {
  const root = mkdtempSync(join(tmpdir(), 'goodb-diag-test-'));
  const diagDir = join(root, 'src/Goodb.Language/Diagnostics');
  const emitDir = join(root, 'src/Goodb.Language/Emit');
  const docsDir = join(root, 'docs');
  const examplesDir = join(docsDir, 'diagnostics/examples');

  mkdirSync(diagDir, { recursive: true });
  mkdirSync(emitDir, { recursive: true });
  mkdirSync(examplesDir, { recursive: true });

  writeFileSync(
    join(emitDir, 'EmitHelpers.cs'),
    'internal static class TypeMap { public const string ValueTypes = "String, Int"; }\n',
  );

  writeFileSync(
    join(diagDir, 'DiagnosticDescriptor.cs'),
    'internal sealed record DiagnosticDescriptor { public const string HelpLinkBase = "https://example.test/diagnostics/"; }\n',
  );

  writeFileSync(join(diagDir, 'DiagnosticDescriptors.cs'), descriptorSource);

  for (const [id, content] of Object.entries(examples)) {
    writeFileSync(join(examplesDir, `${id}.md`), content);
  }

  writeFileSync(join(docsDir, 'diagnostics/missing-examples.txt'), missing);

  return { root, docsDir, cleanup: () => rmSync(root, { recursive: true, force: true }) };
}

const SAMPLE_DESCRIPTORS = `
internal static class DiagnosticDescriptors
{
    private const string Category = "GoodbQL";

    /// <summary>A syntax error.</summary>
    public static readonly DiagnosticDescriptor One = new(
        id: "ORM001",
        title: "Syntax error",
        messageFormat: "Bad token '{0}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An unknown type.</summary>
    public static readonly DiagnosticDescriptor Two = new(
        id: "ORM002",
        title: "Unknown type",
        messageFormat: "Unknown '{0}'; valid: " + TypeMap.ValueTypes,
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );
}
`;

const GOOD_EXAMPLE = `A token could not be parsed.

## Example

\`\`\`goql
module app;
entity User { id: Int @primary
\`\`\`

## Fix

\`\`\`goql
module app;
entity User { id: Int @primary; }
\`\`\`
`;

test('fails and names a new descriptor that has neither an example nor a missing entry', () => {
  const fixture = makeFixtureRepo(SAMPLE_DESCRIPTORS, { ORM001: GOOD_EXAMPLE }, '');
  try {
    const result = checkDiagnostics(fixture.root, fixture.docsDir);
    assert.equal(result.errors.length, 1);
    assert.match(result.errors[0].message, /ORM002/);
  } finally {
    fixture.cleanup();
  }
});

test('passes when every descriptor has either an example or a missing entry', () => {
  const fixture = makeFixtureRepo(SAMPLE_DESCRIPTORS, { ORM001: GOOD_EXAMPLE }, 'ORM002\n');
  try {
    const result = checkDiagnostics(fixture.root, fixture.docsDir);
    assert.deepEqual(result.errors, []);
    assert.equal(result.examples.size, 1);
    assert.equal(result.missing.size, 1);
  } finally {
    fixture.cleanup();
  }
});

test('reads a descriptor of a partial file that uses a constant of the first file', () => {
  const fixture = makeFixtureRepo(SAMPLE_DESCRIPTORS, {}, '');
  try {
    writeFileSync(
      join(fixture.root, 'src/Goodb.Language/Diagnostics/DiagnosticDescriptors.Other.cs'),
      SAMPLE_DESCRIPTORS.replace('private const string Category = "GoodbQL";', '').replaceAll('ORM00', 'ORM10'),
    );
    const result = checkDiagnostics(fixture.root, fixture.docsDir);
    assert.equal(result.errors.length, 4);
  } finally {
    fixture.cleanup();
  }
});

test('fails when an ID is in both examples and missing-examples.txt', () => {
  const fixture = makeFixtureRepo(SAMPLE_DESCRIPTORS, { ORM001: GOOD_EXAMPLE }, 'ORM001\nORM002\n');
  try {
    const result = checkDiagnostics(fixture.root, fixture.docsDir);
    assert.equal(result.errors.length, 1);
    assert.match(result.errors[0].message, /ORM001/);
  } finally {
    fixture.cleanup();
  }
});

test('fails when an example file misses its Fix section or code block', () => {
  const parsed = parseExample('When it happens.\n\n## Example\n\n```goql\nmodule app;\n```\n', 'ORM001.md');
  assert.match(parsed.error, /missing "## Fix" section/);
});

test('renders page with message, explanation, example, and fix', () => {
  const parsed = parseExample(GOOD_EXAMPLE, 'ORM001.md');
  const page = renderDiagnosticPage(
    {
      id: 'ORM001',
      title: 'Syntax error',
      severity: 'Error',
      variants: [
        {
          title: 'Syntax error',
          messageFormat: "Bad token '{0}'",
          description: null,
          summary: 'A syntax error.',
        },
      ],
    },
    parsed,
  );

  assert.match(page, /# ORM001: Syntax error/);
  assert.match(page, /\*\*Severity:\*\* Error/);
  assert.match(page, /Bad token '\{0\}'/);
  assert.match(page, /## When it happens/);
  assert.match(page, /## Example/);
  assert.match(page, /## Fix/);
});

test('unescapes C# format braces in displayed message formats', () => {
  const page = renderDiagnosticPage(
    {
      id: 'ORM585',
      title: 'Mutation that may stay half written',
      severity: 'Warning',
      variants: [
        {
          title: 'Mutation that may stay half written',
          messageFormat: "Wrap in 'atomic {{ ... }}'",
          description: null,
          summary: 'A mutation of more than one write command.',
        },
      ],
    },
    null,
  );

  assert.match(page, /Wrap in 'atomic \{ \.\.\. \}'/);
});

test('malformed example reports only the parse error with repo-root path, not missing-example', () => {
  const broken = 'Only prose, no sections.\n';
  const fixture = makeFixtureRepo(SAMPLE_DESCRIPTORS, { ORM001: broken }, 'ORM002\n');
  try {
    const result = checkDiagnostics(fixture.root, fixture.docsDir);
    assert.equal(result.errors.length, 1);
    assert.equal(result.errors[0].file, 'docs/diagnostics/examples/ORM001.md');
    assert.match(result.errors[0].message, /missing "## Example" section/);
  } finally {
    fixture.cleanup();
  }
});

test('escapes raw angle brackets outside inline code in fallback explanations', () => {
  const page = renderDiagnosticPage(
    {
      id: 'ORM597',
      title: 'Requires PostgreSQL alone',
      severity: 'Error',
      variants: [
        {
          title: 'Requires PostgreSQL alone',
          messageFormat: 'Set <GoodbDatabases>PostgreSql</GoodbDatabases>',
          description: null,
          summary: 'Set <GoodbDatabases>PostgreSql</GoodbDatabases> when using `List<T>`.',
        },
      ],
    },
    null,
  );

  assert.match(page, /Set &lt;GoodbDatabases&gt;PostgreSql&lt;\/GoodbDatabases&gt; when using `List<T>`\./);
});

test('escapes raw angle brackets outside inline code in titles', () => {
  const page = renderDiagnosticPage(
    {
      id: 'ORM670',
      title: "Requires 'as <Type>'",
      severity: 'Error',
      variants: [
        {
          title: "Requires 'as <Type>'",
          messageFormat: "Requires 'as <Type>'",
          description: null,
          summary: 'A read without a type.',
        },
        {
          title: 'Takes no `List<T>` as <Type>',
          messageFormat: 'Takes no collection',
          description: null,
          summary: 'A read of a collection.',
        },
      ],
    },
    null,
  );

  assert.match(page, /^# ORM670: Requires 'as \\<Type>'$/m);
  assert.match(page, /^\*\*Requires 'as &lt;Type&gt;'\*\*$/m);
  assert.match(page, /^\*\*Takes no `List<T>` as &lt;Type&gt;\*\*$/m);
});
