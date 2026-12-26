//! The server that the project itself names, as a local .NET tool. Its version is the project's own, which matters
//! because the language changes with the package that compiles it.

use zed_extension_api::{
    self as zed, Result, Worktree,
    serde_json::{self, Value},
};

use crate::SERVER_NAME;

/// Where .NET looks for the manifest in a folder, in its order.
///
/// .NET goes on to the folders above, and the extension cannot: Zed gives it only files that are inside the worktree and
/// that it has indexed, and does not say why it does not give one. So a project opened by one of its subfolders is served
/// as if it named no server. Manifests below the root do not count either: Zed starts one server for the whole worktree,
/// with the root as its current folder.
const MANIFESTS: [&str; 2] = [".config/dotnet-tools.json", "dotnet-tools.json"];

/// How to start the server that the project names, or `None` when it names none. A project that names one never gets
/// another, which could be of another version of the language.
///
/// `dotnet tool run` decides which file runs. It knows where NuGet keeps its packages and which package serves this
/// platform, and when the tool was not restored it says so on its standard error, which Zed shows.
pub fn command(worktree: &Worktree) -> Result<Option<zed::Command>> {
    let manifests = MANIFESTS
        .into_iter()
        .filter_map(|path| Some((path, worktree.read_text_file(path).ok()?)));

    if !finds_server(manifests)? {
        return Ok(None);
    }

    let dotnet = worktree.which("dotnet").ok_or_else(|| {
        format!("dotnet-tools.json names {SERVER_NAME}, and there is no dotnet in your PATH to run it with")
    })?;

    Ok(Some(zed::Command {
        command: dotnet,
        args: ["tool", "run", SERVER_NAME].map(String::from).to_vec(),
        env: Vec::new(),
    }))
}

/// Whether .NET finds the server in these manifests: it looks no further than the first that is a root. It refuses what is
/// not strictly JSON too, comments included, but reads a file with a byte order mark.
fn finds_server(manifests: impl IntoIterator<Item = (&'static str, String)>) -> Result<bool> {
    for (path, manifest) in manifests {
        let manifest: Value = serde_json::from_str(manifest.trim_start_matches('\u{feff}'))
            .map_err(|error| format!("{path} is not valid JSON: {error}"))?;

        if has_command(&manifest) {
            return Ok(true);
        }

        if manifest["isRoot"] == true {
            break;
        }
    }

    Ok(false)
}

/// Whether a manifest has the command, whatever the package that brings it is called.
fn has_command(manifest: &Value) -> bool {
    let tools = manifest["tools"].as_object().into_iter().flatten();

    tools
        .filter_map(|(_, tool)| tool["commands"].as_array())
        .flatten()
        .any(|command| command == SERVER_NAME)
}

#[cfg(test)]
mod tests {
    use super::*;

    const NAMED: &str = r#"{
      "version": 1,
      "tools": {
        "goodb.tool": { "version": "0.1.0", "commands": ["goodb"] },
        "goodb.languageserver": { "version": "0.1.0", "commands": ["goodb\u002dlanguage-server"] }
      }
    }"#;

    fn is_named(manifests: &[&str]) -> Result<bool> {
        finds_server(MANIFESTS.into_iter().zip(manifests.iter().copied().map(String::from)))
    }

    #[test]
    fn the_command_is_found_among_the_other_tools() {
        assert!(is_named(&[NAMED]).unwrap());
        assert!(is_named(&[&format!("\u{feff}{NAMED}")]).unwrap());
    }

    #[test]
    fn the_name_anywhere_else_is_not_the_command() {
        for manifest in [
            r#"{ "tools": { "goodb-language-server": { "commands": ["goodb"] } } }"#,
            r#"{ "tools": { "goodb.tool": { "version": "goodb-language-server", "commands": ["goodb"] } } }"#,
            r#"{ "commands": ["goodb-language-server"], "tools": {} }"#,
            r#"{}"#,
        ] {
            assert!(!is_named(&[manifest]).unwrap(), "{manifest}");
        }
    }

    #[test]
    fn the_second_manifest_counts_unless_the_first_is_a_root() {
        assert!(is_named(&[r#"{ "isRoot": false, "tools": {} }"#, NAMED]).unwrap());
        assert!(!is_named(&[r#"{ "isRoot": true, "tools": {} }"#, NAMED]).unwrap());
    }

    #[test]
    fn what_dotnet_does_not_read_is_an_error() {
        assert!(is_named(&[""]).is_err());
        assert!(is_named(&[r#"{ "tools": { /* none */ } }"#]).is_err());
    }
}
