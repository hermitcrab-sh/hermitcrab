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
