#!/usr/bin/env python3
r"""Run a terminal command under a pty and read the screen with pyte.
Usage: tests/e2e/terminal-pane.py 'COMMAND' STEP...
Steps: wait:TEXT:SECS, gone:TEXT:SECS, key:ESCAPED, type:TEXT, sleep:S or dump:LABEL.
"""
import fcntl, os, pty, select, struct, sys, termios, time
import pyte

COLS, ROWS = 156, 42
screen = pyte.Screen(COLS, ROWS)
stream = pyte.ByteStream(screen)
raw = bytearray()

pid, fd = pty.fork()
if pid == 0:
    os.environ["TERM"] = "xterm-256color"
    os.environ["COLORTERM"] = "truecolor"
    os.execvp("/bin/zsh", ["/bin/zsh", "-c", sys.argv[1]])
fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", ROWS, COLS, 0, 0))


def pump(timeout):
    end = time.time() + timeout
    while True:
        left = end - time.time()
        if left <= 0:
            return
        r, _, _ = select.select([fd], [], [], min(left, 0.05))
        if not r:
            continue
        try:
            data = os.read(fd, 65536)
        except OSError:
            return
        if not data:
            return
        raw.extend(data)
        if b"\x1b[c" in data or b"\x1b[0c" in data:
            os.write(fd, b"\x1b[?62;22;52c")
        if b"\x1b[6n" in data:
            os.write(fd, b"\x1b[1;1R")
        stream.feed(data)


def text():
    return "\n".join(screen.display)


def dump(label):
    print(f"----- {label} -----")
    print("\n".join(line.rstrip() for line in screen.display).rstrip())
    print("-----")
    sys.stdout.flush()


def save_output():
    if os.environ.get("HC_E2E_RAW"):
        with open(os.environ["HC_E2E_RAW"], "xb") as output:
            output.write(raw)


def until(pred, secs, what):
    end = time.time() + secs
    while time.time() < end:
        pump(0.1)
        if pred():
            return
    dump(f"FAILED waiting for {what}")
    save_output()
    os.kill(pid, 9)
    sys.exit(1)


for step in sys.argv[2:]:
    kind, _, arg = step.partition(":")
    if kind == "wait":
        t, _, s = arg.rpartition(":")
        until(lambda: t in text(), float(s), repr(t))
        print(f"ok: saw {t!r}")
    elif kind == "gone":
        t, _, s = arg.rpartition(":")
        until(lambda: t not in text(), float(s), f"{t!r} to go")
        print(f"ok: {t!r} gone")
    elif kind == "key":
        os.write(fd, arg.encode().decode("unicode_escape").encode("latin-1"))
        pump(0.3)
    elif kind == "type":
        for ch in arg:
            os.write(fd, ch.encode())
            pump(0.05)
        pump(0.3)
    elif kind == "sleep":
        pump(float(arg))
    elif kind == "dump":
        pump(0.5)
        dump(arg)
save_output()
os.kill(pid, 9)
