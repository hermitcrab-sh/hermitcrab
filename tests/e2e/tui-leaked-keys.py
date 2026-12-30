#!/usr/bin/env python3
"""Verify modified function keys and Esc/Space do not leak printable text into the clone URL field."""
import os
import sys
import tempfile
import time

from profile_terminal import Tui, fixture


def main(exe):
    with tempfile.TemporaryDirectory(prefix="hc-leaks-") as folder:
        _, source, env = fixture(folder)
        if len(sys.argv) == 3:
            env["TERM"] = sys.argv[2]
        tui = Tui(exe, source, env)
        try:
            assert tui.wait("Create a profile")
            for key in ("w", "\x1b[B", "\r"):
                tui.key(key)
            tui.type("https://example.invalid/")
            for key in ("\x1b[1;2F", "\x1b[15;2~"):
                tui.key(key)
                tui.pump(0.6)
            tui.type("demo")
            assert tui.wait("https://example.invalid/demo")
            for delay in (0, 0.02):
                if delay:
                    os.write(tui.fd, b"\x1b")
                    time.sleep(delay)
                    os.write(tui.fd, b" ")
                else:
                    os.write(tui.fd, b"\x1b ")
                tui.pump(1)
                assert not tui.exited()
            assert not list(source.iterdir())
        finally:
            tui.close()


if __name__ == "__main__":
    main(os.path.abspath(sys.argv[1]))
