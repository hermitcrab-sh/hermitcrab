#!/usr/bin/env python3
"""Exercise cancellation, confirmation and completion in the plain terminal setup handoff.
Only the isolated fixture runs. The prompt uses a dummy token and no privileged commands.
Usage: python3 tests/e2e/setup-in-pane.py path/to/hermitcrab
"""
import os
import sys
import tempfile

from profile_terminal import Tui, assign, command, fixture

DOTFILE = ".hc-e2e-rc"
MARKER = ".hc-e2e-done"
QUESTIONS = ["Check personal now", "with the repo's version?", "Run chezmoi apply for all of it?"]
YAML = """groups:
  base:
    dotfiles: [.hc-e2e-rc]
    settings:
      macos:
        demo: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/apply.sh}
      linux:
        demo: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/apply.sh}
profiles: {personal: {includes: [base]}}
"""
APPLY = """echo 'e2e: prompt next'
stty -echo < /dev/tty
trap 'stty echo < /dev/tty' EXIT
printf 'Password:' > /dev/tty
read -r input < /dev/tty
[ -n "$input" ] || exit 1
touch "$HOME/.hc-e2e-done"
echo 'e2e: prompt done'
"""


def handoff(exe, source, home, env, token, apply):
    tui = Tui(exe, source, env, token)
    try:
        assert tui.wait("Preview · personal")
        tui.key("a")
        assert tui.wait("c Check · a Set up")
        tui.key("a")
        assert tui.wait("y Confirm")
        if not apply:
            tui.key("n")
            assert tui.wait_for(lambda: "y Confirm" not in tui.shown(), "cancel setup", 5)
            assert not (home / MARKER).exists()
            assert "Check personal now" not in tui.shown()
            # Dismiss any remaining review before opening it again.
            tui.key("\x1b")
            assert tui.wait("Preview · personal")
            tui.key("a")
            assert tui.wait("c Check · a Set up")
            tui.key("a")
            assert tui.wait("y Confirm")
        tui.key("y")
        for index, question in enumerate(QUESTIONS):
            assert tui.wait(question)
            assert tui.wait_for(lambda: any(line.rstrip().endswith("[y/N]") for line in tui.screen.display),
                                "unanswered question", 15)
            tui.key("y\r" if apply or index < len(QUESTIONS) - 1 else "n\r")
        if apply:
            assert tui.wait("Password:")
            assert "e2e: prompt next" in tui.shown()
            tui.type(token)
            tui.key("\r")
            assert tui.wait("e2e: prompt done")
            assert tui.wait("Profile personal: finished")
            assert (home / MARKER).exists()
            assert (home / DOTFILE).read_text() == "from fixture\n"
        else:
            assert not (home / MARKER).exists()
            assert (home / DOTFILE).read_text() == "edited locally\n"
        assert tui.wait("to go back to HermitCrab")
        tui.key("\r")
        assert tui.wait("Preview · personal")
        assert not tui.password_drawn and token.encode() not in tui.raw
    finally:
        tui.close()


def main(hermitcrab):
    password = "test-echo-token"
    with tempfile.TemporaryDirectory(prefix="hc-pane-") as folder:
        home, spec, env = fixture(folder, YAML)
        scripts = spec / ".hermitcrab/settings"
        scripts.mkdir(parents=True)
        (scripts / "check.sh").write_text('test -f "$HOME/.hc-e2e-done"\n')
        (scripts / "apply.sh").write_text(APPLY)
        (spec / "dot_hc-e2e-rc").write_text("from fixture\n")
        (home / DOTFILE).write_text("edited locally\n")
        command(hermitcrab, spec, env, "generate", "personal", "--write")
        assign(hermitcrab, spec, env, "personal")
        handoff(hermitcrab, spec, home, env, password, apply=False)
        handoff(hermitcrab, spec, home, env, password, apply=True)
    print("PASS")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1])))
