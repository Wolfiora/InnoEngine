"""Pipe one benchmark's JSON lines through this passive process-tree observer (psutil)."""

import json
import os
import select
import sys
import time

import psutil


ROLES = ("--script-compiler", "--script-authoring", "--script-execution-worker")


class Observer:
    def __init__(self, pid):
        self.root = psutil.Process(pid)
        self.roles = {self.root: "editor"}
        self.cpu = {}
        self.begin()

    def begin(self):
        self.last = time.monotonic()
        self.launches = {}
        self.cpu_ms = {}
        self.peaks = {"rssMiB": 0, "processes": 0, "threads": 0, "gapMs": 0, "polls": 0}

    def poll(self):
        now = time.monotonic()
        self.peaks["gapMs"] = max(self.peaks["gapMs"], 1000 * (now - self.last))
        self.last = now
        self.peaks["polls"] += 1
        rss = threads = count = 0
        try:
            tree = [self.root, *self.root.children(recursive=True)]
        except psutil.NoSuchProcess:
            return
        for process in tree:
            try:
                with process.oneshot():
                    if process not in self.roles:
                        args = process.cmdline()
                        role = next((role for role in ROLES if role in args), None)
                        if role is None:
                            role = "sdk" if process.name() in ("dotnet", "dotnet.exe") else process.name()
                        self.launches[process.pid] = role
                        self.roles[process] = role
                    role = self.roles[process]
                    times = process.cpu_times()
                    seconds = times.user + times.system
                    elapsed = max(0, seconds - self.cpu.get(process, 0))
                    self.cpu[process] = seconds
                    self.cpu_ms[role] = self.cpu_ms.get(role, 0) + elapsed * 1000
                    rss += process.memory_info().rss
                    threads += process.num_threads()
                    count += 1
            except psutil.NoSuchProcess:
                continue
        self.peaks["rssMiB"] = max(self.peaks["rssMiB"], rss / 2**20)
        self.peaks["processes"] = max(self.peaks["processes"], count)
        self.peaks["threads"] = max(self.peaks["threads"], threads)

    def report(self, record):
        self.peaks["gapMs"] = max(self.peaks["gapMs"], 1000 * (time.monotonic() - self.last))
        record.update(self.peaks, launches=self.launches, sampledCpuMsByRole=self.cpu_ms)
        print(json.dumps(record), flush=True)
        self.begin()


def observe():
    stream = sys.stdin.buffer.raw
    header = json.loads(stream.readline())
    monitor = Observer(header["pid"])
    print(json.dumps(header), flush=True)
    pending = b""
    while True:
        monitor.poll()
        if not select.select([stream], [], [], 0.01)[0]:
            continue
        data = os.read(stream.fileno(), 65536)
        if not data:
            monitor.report({"phase": "shutdown"})
            break
        pending += data
        while b"\n" in pending:
            line, pending = pending.split(b"\n", 1)
            record = json.loads(line)
            if "begin" in record:
                if monitor.peaks["polls"]:
                    monitor.report({"phase": "setup"})
                monitor.begin()
            else:
                monitor.report(record)


if __name__ == "__main__":
    observe()
