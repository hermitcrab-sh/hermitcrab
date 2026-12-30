#!/usr/bin/env python3
"""Measure lone Esc latency from Settings back to the preview. Optional final argument sets ESCDELAY."""
import os
import sys
import tempfile
import time

from profile_terminal import Tui, fixture

LIMIT_MS = 600


def main(exe):
    with tempfile.TemporaryDirectory(prefix="hc-esc-") as folder:
        _, spec, env = fixture(folder, "groups: {tools: {cli: [jq]}}\nprofiles: {test: {includes: [tools]}}\n")
        env.pop("ESCDELAY", None)
        if len(sys.argv) == 3:
            env["ESCDELAY"] = sys.argv[2]
        tui = Tui(exe, spec, env)
        timings = []
        try:
            assert tui.wait("Preview · test")
            for _ in range(5):
                tui.key(",")
                assert tui.wait("unassigned")
                started = time.monotonic()
                os.write(tui.fd, b"\x1b")
                assert tui.wait("Preview · test", 5)
                timings.append((time.monotonic() - started) * 1000)
        finally:
            tui.close()
        print("Escape latency (ms)", timings)
        assert max(timings) < LIMIT_MS


if __name__ == "__main__":
    main(os.path.abspath(sys.argv[1]))
