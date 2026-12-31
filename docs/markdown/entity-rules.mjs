// A rule of an entity is written without '@', in its 'rules' block. This finds a sentence that still writes it
// with '@', as the build refuses it. Code blocks and tables that show the earlier form beside the new one are let be.
import MarkdownIt from 'markdown-it';

const parser = new MarkdownIt({ html: true });

const PREFIX = String.raw`@(?:(?:postgres|sqlite)::)?`;

// A policy is only a rule, and so is what names members, filters or includes. '@check(…)' alone may be of a member.
const FORMS = [
  `${PREFIX}policy(?![A-Za-z0-9_])`,
  `${PREFIX}(?:primary|unique|index)\\((?!(?:name|using):)`,
  `${PREFIX}(?:primary|unique|index)\\([^\`]*\\b(?:where|include):`,
].map((form) => new RegExp(form));

// '@check(…)' of an entity, '@index' in front of the entity, and the same in Portuguese.
const OF_AN_ENTITY = new RegExp(
  `${PREFIX}(?:primary|unique|index|check)(?:\\([^)]*\\))?\`?\\)?(?:\\]\\([^)]*\\))?\\s+` +
    String.raw`(?:(?:of|in front of|before|over|on) (?:an?|the)|(?:antes|acima) d[aeo]|de uma?) (?:entity|trait|entidade)\b` +
    `|(?:[Ii]n front of an|[Oo]n an) \`?(?:entity|trait)\`?,? (?:only )?\`${PREFIX}(?:primary|unique|index|check)`,
);

/** The `{ line, text }` of each sentence of `markdown` that writes a rule of an entity with '@'. */
export function entityRulesWithAt(markdown) {
  const tokens = parser.parse(markdown, {});
  const findings = [];
  let beforeAndAfter = false;
  let line = 0;

  for (const [at, token] of tokens.entries()) {
    // The cells of a table have no lines of their own: they keep that of their row.
    line = token.map?.[0] ?? line;

    if (token.type === 'table_open') {
      beforeAndAfter = isBeforeAndAfter(tokens, at);
    } else if (token.type === 'table_close') {
      beforeAndAfter = false;
    } else if (token.type === 'inline' && !beforeAndAfter) {
      const text = token.content.replace(/\s+/g, ' ');

      if (OF_AN_ENTITY.test(text) || FORMS.some((form) => form.test(text))) {
        findings.push({ line: line + 1, text });
      }
    }
  }

  return findings;
}

// A table of the earlier or the wrong forms says so in its first heading.
function isBeforeAndAfter(tokens, at) {
  const headings = [];

  for (let next = at + 1; tokens[next].type !== 'thead_close'; next++) {
    if (tokens[next].type === 'inline') {
      headings.push(tokens[next].content);
    }
  }

  return /^(Earlier|Before|Wrong|Antes|Anterior|Errado)\b/.test(headings[0] ?? '');
}
