#!/usr/bin/env python3
"""Verify preview navigation, explicit assignment and the preservation of unrelated config."""
import json
import os
import sys
import tempfile

from profile_terminal import Tui, assign, command, fixture

YAML = """groups:
  common: {manual: {login: Sign in}}
  standard: {wishes: {full: Full install}}
  dev: {wishes: {tools: Developer tools}}
profiles:
  standard: {includes: [common, standard]}
  minimal-dev: {includes: [common, dev]}
  kiosk: {includes: [common]}
"""


def main(exe):
    with tempfile.TemporaryDirectory(prefix="hc-profiles-") as folder:
        home, source, env = fixture(folder, YAML)
        config = home / ".config/chezmoi/chezmoi.toml"
        config.parent.mkdir(parents=True)
        original = '[diff]\npager = "cat"\n[data]\nemail = "fixture@example.invalid"\n'
        config.write_text(original)
        for profile in ("standard", "minimal-dev", "kiosk"):
            command(exe, source, env, "generate", profile, "--write")
        tui = Tui(exe, source, env)
        try:
            assert tui.wait("Preview · standard")
            for key, name in [("l", "minimal-dev"), ("\x1b[C", "kiosk"), ("h", "minimal-dev")]:
                tui.key(key)
                assert tui.wait("Preview · " + name)
                assert config.read_text() == original
            tui.key("a")
            assert tui.wait("s Assign")
            tui.key("s")
            assert tui.wait("y Confirm")
            assert config.read_text() == original
            tui.key("y")
            assert tui.wait_for(lambda: "minimal-dev" in config.read_text(), "save assignment", 10)
        finally:
            tui.close()

        for profile, expected in [("minimal-dev", "wishes.tools"), ("standard", "wishes.full"), ("kiosk", None)]:
            if profile != "minimal-dev":
                assign(exe, source, env, profile)
            status = json.loads(command(exe, source, env, "status", "--json"))
            ids = {row["id"] for row in status["items"]}
            assert ids == ({"manual.login", expected} if expected else {"manual.login"}), ids
            assert all(line in config.read_text() for line in original.splitlines())
            assert (source / "hermitcrab.yaml").read_text() == YAML
            assert not (source / ".chezmoi.toml.tmpl").exists()


if __name__ == "__main__":
    main(os.path.abspath(sys.argv[1]))
