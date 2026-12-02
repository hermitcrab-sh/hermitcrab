# WinGet fixtures

Captured on 2026-10-23 from the Windows Server 2025 runner (winget v1.29.380), so the WinGet backend is
tested against real output rather than what we guessed it would print.

- `configuration.dsc.yaml`: the input. Git.Git is installed, Microsoft.PowerShell is pinned to 7.4.0.0
  while 7.6.7.0 is installed, and jqlang.jq is not installed.
- `configure-test.txt`: `winget configure test -f configuration.dsc.yaml --accept-configuration-agreements
  --disable-interactivity`. Exit code 1. The banner's `©` arrived garbled (the console was code page 437),
  so the backend must set UTF-8 output rather than trust the console's code page.
- `export.json`: `winget export -o <file> --include-versions`. Exit code 0, with "not available from any
  source" warnings on stdout for packages outside the winget source.

What the capture showed:

- `configure test` gives one verdict per resource: "System is in / is not in the described configuration
  state." It does **not** distinguish a missing package (jq) from a wrong version (PowerShell); both read
  "is not in".
- `export.json` does: jq is absent, and PowerShell is present at 7.6.7.0. Versions are not always numeric
  (`> 1.8.10`).
- `winget list --id jqlang.jq --exact` for a missing package exits -1978335212 (0x8A150014, no
  applications found).

## `winget list`

Captured on 2026-11-09 from winvm (Windows 11 Pro 25H2 arm64, winget v1.29.380, en-US), through
`cmd /c "winget list --accept-source-agreements --disable-interactivity > file 2>&1"` so the output is
redirected, as HermitCrab runs it. 0.5 seconds for 94 packages. The `Microsoft.WinGet.Client` PowerShell module
isn't installed there, and winget 1.29 has no structured output for `list`.

- `list.txt`: 14 of the 94 rows, copied from the capture and laid out at its column positions (Id at 64,
  Version at 152, Available at 173, Source at 193: the widest cells plus one space), CRLF line ends as captured.
  They cover updates (Git.Git, Microsoft.Teams with the widest versions, Microsoft.WindowsTerminal), none
  (GitHub.cli), a non-numeric version (`> 1.8.10`), an id listed twice (Microsoft.UI.Xaml.2.8), ids with a `+`
  and with spaces (`ARP\Machine\X86\Microsoft Copilot`), and packages no source knows (empty Source).
- `list-no-updates.txt`: `winget list --id GitHub.cli`, byte for byte.

What the capture showed:

- Redirected, winget sizes every column to its longest cell and truncates nothing: no `…`, and no progress
  spinner in the file.
- With no update anywhere in the table, the **Available column is left out** entirely.
- The header is in the display language (only English was captured), so the parser reads English headers and
  otherwise gives no versions rather than guessing.
- `winget list --id No.Such.Package` prints "No installed package found matching input criteria." and exits 0
  through cmd.

## `winget search`

Captured on 2026-11-10 from winvm (Windows 11 Pro 25H2 arm64, winget v1.29.380, en-US), through
`cmd /c "winget search <query> --accept-source-agreements --disable-interactivity > file 2>&1"`, so the output is
redirected, as HermitCrab runs it. Read-only; the capture's temp folder was deleted afterwards.

- `search-ripgrep.txt`: `winget search ripgrep`, byte for byte (8 rows, CRLF). Exit 0.
- `search-firefox.txt`: 8 of the 333 rows of `winget search firefox`, copied at their captured column positions (Id at
  48, Version at 93, Match at 109, Source at 132), CRLF as captured: a Moniker match, a Command match, Tag matches, a row
  whose Match is empty (the name matched), the msstore package (`9NZVDKPMR9RD`, version `Unknown`) and the widest
  version (`12.20.2@158.0.1`).
- `search-none.txt`: `winget search hermitcrab-no-such-package`. Exit -1978335212 (0x8A150014).

What the capture showed:

- The columns are Name, Id, Version, Match, Source. With `--source winget` the **Source column is left out**.
- Results from every source come in one table; the Microsoft Store's have a product id and version `Unknown`.
- winget orders by how the query matched (moniker, then command, then tag, then name), and Match is empty for a name or
  id match.
- 333 rows for `firefox` took a couple of seconds; `--count` caps it.
