# mise fixtures

**Constructed, not recorded.** mise isn't installed on the machine this backend was written on, and HermitCrab
doesn't install tools to test itself, so these files follow mise's documentation and source (read on 2026-11-10)
rather than a capture. Replace them with real output, and note the mise version here, the first time the backend
runs against a real mise.

- `config.toml`: a global config as `chezmoi cat ~/.config/mise/config.toml` renders it, with every `[tools]`
  form mise documents: a string, an array of versions, an inline table with `os`, a backend-prefixed key, and a
  `[tools."<name>"]` table. `[env]` and `[settings]` aren't tools.
- `ls-global.json`: `mise ls --global --json` for a machine whose own config differs from the repo's: node,
  ripgrep and npm:prettier are installed at what's asked for; python has 3.14 installed and 3.13 not; go is asked
  for at 1.24 here, not the repo's 1.25; usage isn't in this machine's config at all; cargo:eza isn't installed.
- `outdated.json`: `mise outdated --json` with node behind within its `22` request.
- `ls-installed.json`: `mise ls --installed --json`, for a toolchain check looking for mise's copies of a runtime it
  doesn't own: two Node versions (one no config asks for) and Rust, in rustup's own homes as mise's Rust uses them.

Where each shape comes from:

- `mise ls --json`: there's no sample in the docs. The help text says it's "an object keyed by tool name"; the
  record fields are those of `JSONToolVersion` in `src/cli/ls.rs`: `version`, `requested_version` and `source`
  only when a config asks for the version, `install_path`, `installed`, `active` (and `symlinked_to`, `broken`,
  `scheduled_for_pruning` when they apply). A requested version that isn't installed has `installed: false`; there's
  no "missing" field. The `source` object's shape is taken from the `mise outdated` docs sample.
- `--global` keeps only what the global config asks for (`config::is_global_config` in `ls.rs`).
- `mise outdated --json`: the docs' own sample, keyed by tool. Tools that are up to date aren't listed. Without
  `--bump`, `latest` is the newest version within the request (`22` → 22.x).
- Not confirmed: whether mise keys a registry tool by its short name (`node`) or its backend's full one
  (`core:node`, `aqua:…`); HermitCrab matches either.
