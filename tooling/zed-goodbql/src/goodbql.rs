//! Starts `goodb-language-server` for `.goql` files and their migrations. It is the local .NET tool of the project, or
//! else the one in the user's `PATH`.
//!
//! `lsp.goodbql.binary` of the settings has no code here: Zed applies it on its own, and does not call
//! [`language_server_command`](zed::Extension::language_server_command) when `binary.path` is set.

mod local_tool;

use zed_extension_api::{self as zed, LanguageServerId, Result, Worktree};

/// The command of the server: in the manifest of a local tool, and in the `PATH`.
const SERVER_NAME: &str = "goodb-language-server";

struct GoodbqlExtension;

impl zed::Extension for GoodbqlExtension {
    fn new() -> Self {
        Self
    }

    fn language_server_command(&mut self, _server: &LanguageServerId, worktree: &Worktree) -> Result<zed::Command> {
        if let Some(command) = local_tool::command(worktree)? {
            return Ok(command);
        }

        in_path(worktree.which(SERVER_NAME))
    }
}

/// The server that was found in the `PATH`. Zed shows the error in the status of the language server, so it says what
/// the user can do.
fn in_path(found: Option<String>) -> Result<zed::Command> {
    let command = found.ok_or_else(|| {
        format!(
            "{SERVER_NAME} was not found. Name it in the project's dotnet-tools.json (dotnet tool install \
             Goodb.LanguageServer), put it in your PATH, or set lsp.goodbql.binary.path in Zed's settings"
        )
    })?;

    Ok(zed::Command {
        command,
        args: Vec::new(),
        env: Vec::new(),
    })
}

zed::register_extension!(GoodbqlExtension);

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_server_of_the_path_is_started_as_it_is() {
        let command = in_path(Some("/bin/goodb-language-server".to_string())).unwrap();

        assert_eq!(command.command, "/bin/goodb-language-server");
        assert!(command.args.is_empty());
    }

    #[test]
    fn without_one_the_error_says_the_three_ways_to_have_one() {
        let error = in_path(None).unwrap_err();

        for way in ["dotnet-tools.json", "PATH", "lsp.goodbql.binary.path"] {
            assert!(error.contains(way), "{error}");
        }
    }
}
