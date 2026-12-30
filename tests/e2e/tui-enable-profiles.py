#!/usr/bin/env python3
"""A retired source stays untouched, whether a template or a hand-written config already exists."""
import os
import sys
import tempfile

from profile_terminal import Tui, fixture

EMAIL = "e2e@example.com"
TEMPLATE = '[data]\n    email = "' + EMAIL + '"\n\n[diff]\n    pager = "cat"\n'
CONFIG = (
    "# Written by hand.\n"
    "[diff]\n"
    '    pager = "cat"\n'
    "\n"
    "[merge]\n"
    '    command = "vimdiff"\n'
    '    args = ["-d", "{{ .Destination }}", "{{ .Source }}"]\n'
    "\n"
    "[data]\n"
    '    email = "' + EMAIL + '"\n'
)


def main(exe):
    for template in (True, False):
        with tempfile.TemporaryDirectory(prefix="hc-refuse-") as folder:
            home, source, env = fixture(folder, "items: []\n")
            if template:
                (source / ".chezmoi.toml.tmpl").write_text(TEMPLATE)
            config = home / ".config/chezmoi/chezmoi.toml"
            config.parent.mkdir(parents=True)
            config.write_text(CONFIG)

            def snapshot():
                return {file: file.read_bytes() for root in (source, home) for file in root.rglob("*") if file.is_file()}

            before = snapshot()
            tui = Tui(exe, source, env)
            try:
                assert tui.wait("left untouched")
                assert "Choose a fresh folder" in tui.shown()
                assert "Enable profiles" not in tui.shown()
                assert not tui.exited()
            finally:
                tui.close()
            assert snapshot() == before


if __name__ == "__main__":
    main(os.path.abspath(sys.argv[1]))
