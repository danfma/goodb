# GoodbQL for Orca

A plugin of [Orca](https://github.com/stablyai/orca) that colors `.goql` files and their migrations, `.goml`. It needs
Orca 1.4.246 or later. It is data only (`execution: data`): nothing of it runs, and Orca asks for no approval.

## Install from this folder

In a clone of the Goodb repository:

```sh
cd tooling/orca-goodbql
orca plugin validate .
orca plugin dev watch .    # loads this folder into Orca and prints its logs; Ctrl-C unloads it
```

The plugin stays loaded while the second command runs. Other ways to install a folder are in the
[guide of Orca to plugins](https://github.com/stablyai/orca/blob/main/docs/reference/plugin-authoring.md).

## What it does not do

- Blocks of code in Markdown and in the chat are not colored: Orca colors there only the languages that it has built in.
- It shows no errors, completion or hover: an Orca plugin has no place for a language server. The
  [Zed extension](../zed-goodbql/README.md) does.

## Change it

The grammars in `syntaxes/` are copies of those of `tooling/grammar/goodbql-textmate`: change the originals, and copy
them here. `tooling/grammar/validate-grammar.sh` fails when a copy is not its original. The `version` of
`orca-plugin.json` is the plugin's own, and goes up when what the plugin holds changes.
