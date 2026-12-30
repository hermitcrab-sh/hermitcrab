"""Isolated pty fixtures for the profile shell. Requires pyte."""
import fcntl
import os
from pathlib import Path
import pty
import select
import signal
import struct
import subprocess
import termios
import time

import pyte

ANSWERS = [(b"\x1b[c", b"\x1b[?62;22;52c"), (b"\x1b[0c", b"\x1b[?62;22;52c"), (b"\x1b[6n", b"\x1b[1;1R")]
COLS, ROWS = 156, 42


def fixture(folder, yaml=None):
    root = Path(folder).resolve()
    home, spec = root / "home", root / "source"
    home.mkdir()
    spec.mkdir()
    if yaml is not None:
        (spec / "hermitcrab.yaml").write_text(yaml)
    env = dict(os.environ, HOME=str(home), USERPROFILE=str(home), XDG_CONFIG_HOME=str(home / ".config"),
               TERM="xterm-256color", COLORTERM="truecolor", HERMITCRAB_PREFS_DIR=str(home / "prefs"))
    env.pop("TMUX", None)
    return home, spec, env


def command(exe, spec, env, *args):
    return subprocess.run([exe, *args, "--source", spec], env=env, check=True, stdin=subprocess.DEVNULL,
                          capture_output=True, text=True, timeout=30).stdout


def assign(exe, spec, env, profile):
    review = command(exe, spec, env, "assign", profile)
    token = next(line.split()[3] for line in review.splitlines() if line.startswith("Repeat with --save "))
    command(exe, spec, env, "assign", profile, "--save", token)


class Tui:
    """hermitcrab in a pty, read through pyte. Every byte written to it is kept, to check the password never is."""

    def __init__(self, hermitcrab, spec, env, password=None):
        self.pid, self.fd = pty.fork()
        if self.pid == 0:
            os.execvpe(hermitcrab, [hermitcrab, "--source", spec], env)
        fcntl.ioctl(self.fd, termios.TIOCSWINSZ, struct.pack("HHHH", ROWS, COLS, 0, 0))
        self.screen = pyte.Screen(COLS, ROWS)
        self.stream = pyte.ByteStream(self.screen)
        self.status = None
        self.password = password
        self.raw = bytearray()
        self.password_drawn = False

    def exited(self):
        if self.status is None:
            done, code = os.waitpid(self.pid, os.WNOHANG)
            if done:
                self.status = code
        return self.status is not None

    def pump(self, seconds):
        end = time.time() + seconds
        while time.time() < end and not self.exited():
            if select.select([self.fd], [], [], 0.02)[0]:
                try:
                    data = os.read(self.fd, 65536)
                except OSError:
                    return
                self.raw.extend(data)
                self.stream.feed(data)
                for question, answer in ANSWERS:
                    if question in data:
                        os.write(self.fd, answer)
                if self.password and self.password in self.shown():
                    self.password_drawn = True

    def shown(self):
        return "\n".join(line.rstrip() for line in self.screen.display)

    def wait(self, text, seconds=30):
        return self.wait_for(lambda: text in self.shown(), repr(text), seconds)

    def wait_for(self, pred, what, seconds):
        end = time.time() + seconds
        while time.time() < end and not self.exited():
            self.pump(0.01)
            if pred():
                return True
        print(f"MISS {what}\n{self.shown().rstrip()}")
        return False

    def key(self, text):
        os.write(self.fd, text.encode())
        self.pump(0.4)

    def type(self, text):
        for ch in text:
            os.write(self.fd, ch.encode())
            self.pump(0.05)

    def snap(self, label):
        print(f"--- {label} ---\n{self.shown().rstrip()}\n")

    def close(self):
        """Kill it and reap it without blocking. The pty's master is closed first: a process whose output nobody reads
        can't finish exiting (macOS drains the tty on close), and a blocking waitpid then hangs the script for good."""
        self.pump(1)
        if not self.exited():
            os.kill(self.pid, signal.SIGKILL)
        os.close(self.fd)
        end = time.time() + 10
        while not self.exited() and time.time() < end:
            time.sleep(0.1)
        if not self.exited():
            print(f"WARN pid {self.pid} still hadn't exited 10 s after SIGKILL")
