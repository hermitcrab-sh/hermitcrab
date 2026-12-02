# Python install manager fixtures

**Constructed, not recorded**: there's no Windows box here. Read on 2026-11-10 from pymanager `main` at
e634365f152e76c83a85b5d7f444dc287cfb4e31 (same as release 26.4 for these paths) and python.org's live index.

- `list-only-managed.jsonl`: `pymanager list --only-managed --format=jsonl`. `src/manage/list_command.py` prints
  one `json.dumps(install, default=str)` per install, so keys are separated by `", "` and `": "`. Each record is the
  index entry from https://www.python.org/ftp/python/index-windows.json (the 3.14 one copied from it, shortened), plus
  `source`, and `prefix`, `executable` (rewritten to the install's own path) and `default` from `src/manage/installs.py`.
  `--only-managed` leaves out the registry's and the Store's (`unmanaged`) installs. The tag carries the platform:
  `3.14-64`, or `3.14-arm64` on ARM64.

Not confirmed on a real box: whether `--format=jsonl` (rather than `--format jsonl`) is how the option is spelled, and
how `prefix / ".\\python.exe"` prints (`…\python.exe` or `…\.\python.exe`); the check reads only `tag`.
