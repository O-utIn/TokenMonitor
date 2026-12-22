#!/usr/bin/env python3
import os
import pty
import re
import select
import signal
import subprocess
import sys
import time
import json

AGY_BIN = os.path.expanduser("~/.local/bin/agy")
ANSI_RE = re.compile(r"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])")


def main():
    if not os.path.exists(AGY_BIN):
        sys.exit(1)

    master_fd, slave_fd = pty.openpty()
    proc = subprocess.Popen(
        [AGY_BIN],
        stdin=slave_fd,
        stdout=slave_fd,
        stderr=slave_fd,
        close_fds=True,
        preexec_fn=os.setsid,
    )
    os.close(slave_fd)

    output = []
    sent_usage = False
    start = time.time()

    try:
        while time.time() - start < 7.0:
            r, _, _ = select.select([master_fd], [], [], 0.2)
            if r:
                try:
                    data = os.read(master_fd, 4096).decode("utf-8", errors="ignore")
                    if data:
                        output.append(data)
                except OSError:
                    break

            elapsed = time.time() - start
            if not sent_usage and elapsed > 1.8:
                os.write(master_fd, b"/usage\r")
                sent_usage = True

            if sent_usage and elapsed > 4.5:
                break
    finally:
        try:
            os.killpg(os.getpgid(proc.pid), signal.SIGTERM)
        except OSError:
            pass
        try:
            os.close(master_fd)
        except OSError:
            pass

    clean = ANSI_RE.sub("", "".join(output))
    matches = re.findall(r"(\d+(?:\.\d+)?)\s*%", clean)
    if matches:
        pct = float(matches[-1])
        pct = max(0.0, min(100.0, pct))
        print(json.dumps({"remaining": pct, "limit": 100.0, "unit": "percentage", "modelName": "Gemini / Claude"}))
        sys.exit(0)

    sys.exit(1)


if __name__ == "__main__":
    main()
