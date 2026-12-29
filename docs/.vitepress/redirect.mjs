// Client-side anchor redirection for stub pages left behind when a long guide is split.

/**
 * Computes the relative HTML target (`./page.html#fragment`) for a `window.location.hash` value,
 * or `null` when the hash is empty, malformed, or not in `anchors`.
 */
export function redirectTarget(rawHash, anchors) {
  if (!rawHash || rawHash === '#') {
    return null;
  }

  let hash;
  try {
    hash = decodeURIComponent(rawHash.startsWith('#') ? rawHash.slice(1) : rawHash);
  } catch {
    return null;
  }

  if (!Object.hasOwn(anchors, hash)) {
    return null;
  }

  const entry = anchors[hash];
  const hashIndex = entry.indexOf('#');
  const page = hashIndex === -1 ? entry : entry.slice(0, hashIndex);
  const fragment = hashIndex === -1 ? hash : entry.slice(hashIndex + 1);

  return `./${page}.html#${encodeURIComponent(fragment)}`;
}

/** Redirects the browser when the current hash matches a moved section in `anchors`. */
export function redirectFromHash(anchors) {
  const target = redirectTarget(window.location.hash, anchors);
  if (target !== null) {
    window.location.replace(target);
  }
}
