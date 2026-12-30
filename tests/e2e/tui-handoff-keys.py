#!/usr/bin/env python3
"""An explicit plain-terminal setup must receive the first answer after the UI hands off the terminal."""
import os
import sys
import tempfile

from profile_terminal import Tui, assign, command, fixture


def main(exe):
    with tempfile.TemporaryDirectory(prefix="hc-handoff-") as folder:
        home, spec, env = fixture(folder, "groups: {base: {manual: {login: Sign in}}}\nprofiles: {test: {includes: [base]}}\n")
        command(exe, spec, env, "generate", "test", "--write")
        assign(exe, spec, env, "test")
        tui = Tui(exe, spec, env)
        try:
            assert tui.wait("Preview · test")
            tui.key("a")
            assert tui.wait("c Check · a Set up")
            tui.key("a")
            assert tui.wait("y Confirm")
            tui.key("y")
            assert tui.wait("Check test now")
            assert tui.wait("[y/N]")
            tui.key("n\r")
            assert tui.wait("Nothing changed.")
            tui.key("\r")
            assert tui.wait("Preview · test")
            assert not (spec / "fleet").exists()
        finally:
            tui.close()


if __name__ == "__main__":
    main(os.path.abspath(sys.argv[1]))
