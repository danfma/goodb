# GoodbQL for Orca

A plugin of [Orca](https://github.com/stablyai/orca) that colors `.goql` files and their migrations, `.goml`. It needs
Orca 1.4.246 or later. It is data only (`execution: data`): nothing of it runs, and Orca asks for no approval.

## Install from this folder

In a clone of the Goodb repository, with the Orca desktop app:

1. Settings → Plugins → **Turn on plugins**.
2. **Development folders…** → add `tooling/orca-goodbql`.
3. Enable the plugin. It stays loaded from the folder, and follows what changes there.

From a terminal, in `tooling/orca-goodbql`:

```sh
orca plugin validate .
orca plugin dev load .    # the same as steps 2 and 3; 'orca plugin dev unload .' removes it
```

See the [guide of Orca to plugins](https://github.com/stablyai/orca/blob/main/docs/reference/plugin-authoring.md).

## What it does not do

- Blocks of code in Markdown and in the chat are not colored: Orca colors there only the languages that it has built in.
- The SQL inside the `sql` blocks of a migration has no color: the plugin brings no grammar of SQL, and Orca lends none
  to a plugin.
- It shows no errors, completion or hover: an Orca plugin has no place for a language server. The
  [Zed extension](../zed-goodbql/README.md) does.

## Change it

The grammars in `syntaxes/` are copies of those of `tooling/grammar/goodbql-textmate`: change the originals, and copy
them here. `tooling/grammar/validate-grammar.sh` fails when a copy is not its original. The `version` of
`orca-plugin.json` is the plugin's own, and goes up when what the plugin holds changes.
