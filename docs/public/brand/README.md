# The mark of Goodb

The letter G and the cylinder of a database as one shape. Every SVG keeps its named layers (`inkscape:label`).

| File | Use it for |
| --- | --- |
| `logo.svg` | The mark on a light background |
| `logo-dark.svg` | The mark on a dark background |
| `logo-mono.svg` | The mark in one colour: it takes `currentColor` |
| `logo-small.svg` | 16 to 32 pixels, with fewer parts. It takes the colours of `logo-dark.svg` where the browser is dark |
| `wordmark.svg` | The mark beside the name, on a light background |
| `wordmark-dark.svg` | The mark beside the name, on a dark background |
| `icon.png` | The icon of the NuGet packages: 128 by 128, transparent, readable on white and on dark |

The files are here because VitePress copies `docs/public` into the site as it is. The site of a version takes them from
`main`, with the frame of `../../.vitepress/build-site.mjs`. The `README.md` of the repository and
`src/Directory.Build.props` use these same files.

## How `icon.png` was made

It is `logo-small.svg`, in its light colours, drawn by headless Chrome at 128 by 128. From this folder:

```sh
sed 's/width="512" height="512"/width="128" height="128"/' logo-small.svg > /tmp/icon.svg
chrome --headless=new --default-background-color=00000000 --hide-scrollbars --window-size=128,128 \
  --screenshot="$PWD/icon.png" file:///tmp/icon.svg
```

The machine has to be in the light appearance, or the picture takes the dark colours.
