// Reads the newest published `v*` tag from git by SemVer precedence so the site can tell readers
// when it documents unreleased changes ahead of the last published version.
import { execFileSync } from 'node:child_process';

const SEMVER_TAG =
  /^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$/;

const DIGITS = /^\d+$/;

/**
 * Parses a SemVer 2.0.0 `v*` tag into comparable fields, or returns `null` if the tag is not a
 * valid `vMAJOR.MINOR.PATCH` version.
 */
export function parseVersion(tag) {
  if (typeof tag !== 'string') {
    return null;
  }

  const match = SEMVER_TAG.exec(tag);
  if (match === null) {
    return null;
  }

  const [, major, minor, patch, rawPrerelease] = match;
  const prerelease = [];

  if (rawPrerelease !== undefined) {
    for (const part of rawPrerelease.split('.')) {
      if (DIGITS.test(part)) {
        if (part.length > 1 && part.startsWith('0')) {
          return null;
        }

        prerelease.push({ numeric: true, value: BigInt(part) });
      } else {
        prerelease.push({ numeric: false, value: part });
      }
    }
  }

  return {
    tag,
    version: tag.slice(1),
    major: BigInt(major),
    minor: BigInt(minor),
    patch: BigInt(patch),
    prerelease,
  };
}

/**
 * Compares two SemVer `v*` tags (or parsed versions) by SemVer 2.0.0 precedence.
 * Build metadata is ignored; pre-release versions sort before their corresponding release.
 */
export function compareVersions(left, right) {
  const a = typeof left === 'string' ? parseVersion(left) : left;
  const b = typeof right === 'string' ? parseVersion(right) : right;

  if (a === null || b === null) {
    throw new TypeError(`Expected valid SemVer v* tags, got "${left}" and "${right}"`);
  }

  const coreDiff =
    compareScalar(a.major, b.major) ||
    compareScalar(a.minor, b.minor) ||
    compareScalar(a.patch, b.patch);

  if (coreDiff !== 0) {
    return coreDiff;
  }

  const aPre = a.prerelease;
  const bPre = b.prerelease;

  if (aPre.length === 0 && bPre.length === 0) {
    return 0;
  }

  if (aPre.length === 0) {
    return 1;
  }

  if (bPre.length === 0) {
    return -1;
  }

  const shared = Math.min(aPre.length, bPre.length);

  for (let i = 0; i < shared; i += 1) {
    const x = aPre[i];
    const y = bPre[i];

    if (x.numeric && y.numeric) {
      const diff = compareScalar(x.value, y.value);
      if (diff !== 0) {
        return diff;
      }
    } else if (x.numeric !== y.numeric) {
      return x.numeric ? -1 : 1;
    } else {
      const diff = compareScalar(x.value, y.value);
      if (diff !== 0) {
        return diff;
      }
    }
  }

  return aPre.length - bPre.length;
}

/** Returns `{ tag, version }` for the highest SemVer `v*` tag in `tags`, or `null` if none match. */
export function latestPublishedTag(tags) {
  let latest = null;

  for (const raw of tags) {
    const parsed = parseVersion(raw);
    if (parsed === null) {
      continue;
    }

    if (latest === null || compareVersions(parsed, latest) > 0) {
      latest = parsed;
    }
  }

  return latest === null ? null : { tag: latest.tag, version: latest.version };
}

/**
 * What the published part of the site is built from: the branch `docs-v<version>` of the remote when it
 * exists, which carries corrections to the documentation of that version, and else the newest tag. `ref` is
 * what git reads, and `name` is what GitHub addresses use.
 */
export function publishedSource(repositoryRoot) {
  const latest = latestTag(repositoryRoot);

  if (latest === null) {
    throw new Error('No v* release tag found in git; fetch tags before publishing the site.');
  }

  const branch = `docs-v${latest.version}`;
  const remote = `refs/remotes/origin/${branch}`;
  const hasBranch = runGit(repositoryRoot, ['rev-parse', '--verify', '--quiet', remote]) !== null;

  return hasBranch
    ? { ...latest, name: branch, ref: remote }
    : { ...latest, name: latest.tag, ref: `refs/tags/${latest.tag}` };
}

/** Resolves the version-notice state for the current commit in `repositoryRoot`. */
export function readVersionNotice(repositoryRoot) {
  const latest = latestTag(repositoryRoot);

  if (latest === null) {
    return { show: true, tag: null, version: null };
  }

  const headCommit = runGit(repositoryRoot, ['rev-parse', '--verify', 'HEAD']);
  const tagCommit = runGit(repositoryRoot, ['rev-parse', '--verify', `refs/tags/${latest.tag}^{commit}`]);
  const atPublishedTag = headCommit !== null && tagCommit !== null && headCommit === tagCommit;

  return {
    show: !atPublishedTag,
    tag: latest.tag,
    version: latest.version,
  };
}

function latestTag(repositoryRoot) {
  const tagOutput = runGit(repositoryRoot, ['tag', '--list', 'v*']);

  return latestPublishedTag(tagOutput ? tagOutput.split(/\r?\n/).filter(Boolean) : []);
}

function compareScalar(a, b) {
  if (a < b) {
    return -1;
  }

  if (a > b) {
    return 1;
  }

  return 0;
}

function runGit(cwd, args) {
  try {
    return execFileSync('git', args, {
      cwd,
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'ignore'],
    }).trim();
  } catch {
    return null;
  }
}
