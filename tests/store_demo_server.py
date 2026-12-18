"""Demo SSH and SFTP server for the Microsoft Store screenshots. Serves a fixed build-server scene
on loopback with a tiny command set. No operating-system shell is launched."""
import asyncio
import hashlib
import json
import os
import posixpath
import sys
import time
from pathlib import Path
from urllib.parse import quote
import asyncssh

HOST, USER, HOME = "build-01", "dev", "/home/dev"
NIGHTLY = "/srv/builds/nightly"
# Downloads of this file pause at 42% until the screenshot driver creates the "release" file.
HELD = NIGHTLY + "/artifacts/game-server-1.8.42-win-x64.zip"

BUILD_LOG = """\
[09:41:02] checkout   main @ 8f3c2d1
[09:41:05] restore    packages ............... OK
[09:42:37] compile    game-server ............ OK  (0 warnings)
[09:43:58] test       unit (1,284) ........... OK
[09:46:20] test       smoke suite (42) ....... OK
[09:46:51] package    win-x64 ................ OK
[09:47:13] package    linux-x64 .............. OK
[09:47:20] publish    nightly-2412 ........... OK
"""
SERVER_LOG = """\
2026-12-18 09:48:02.114 INFO  [boot]    game-server 1.8.42 (nightly-2412) starting on build-01
2026-12-18 09:48:02.391 INFO  [config]  loaded config/server.toml (profile: qa)
2026-12-18 09:48:03.007 INFO  [db]      connected to db-qa:5432/game (pool 32)
2026-12-18 09:48:03.122 INFO  [cache]   redis cluster ready (3 nodes)
2026-12-18 09:48:03.540 INFO  [net]     listening on tcp 25010, udp 27010
2026-12-18 09:48:04.002 INFO  [match]   matchmaking workers: 8
2026-12-18 09:51:17.880 INFO  [auth]    session opened user=qa-bot-01 region=kr
2026-12-18 09:51:18.204 INFO  [auth]    session opened user=qa-bot-02 region=kr
2026-12-18 09:51:19.611 INFO  [match]   room r-1042 created mode=ranked players=2
2026-12-18 09:52:40.093 INFO  [auth]    session opened user=qa-bot-03 region=jp
2026-12-18 09:53:02.518 INFO  [match]   room r-1043 created mode=casual players=4
2026-12-18 09:54:11.736 INFO  [store]   purchase ok user=qa-bot-02 item=skin_aurora
2026-12-18 09:55:27.304 INFO  [match]   room r-1042 finished winner=qa-bot-01 duration=03:51
2026-12-18 09:56:45.981 INFO  [health]  cpu 18% mem 1.7 GiB sessions 96 rooms 21
2026-12-18 09:58:41.203 WARN  [match]   queue wait 4.8s exceeds target 4.0s (mode=ranked)
2026-12-18 09:58:41.209 INFO  [match]   scaling matchmaking workers 8 -> 10
2026-12-18 09:59:02.447 INFO  [match]   queue wait back to 2.1s (mode=ranked)
2026-12-18 10:00:00.000 INFO  [daily]   reset quests for 12,408 players
2026-12-18 10:00:13.652 INFO  [auth]    session opened user=qa-bot-07 region=kr
2026-12-18 10:01:30.119 WARN  [net]     slow client user=qa-bot-11 rtt=412ms
2026-12-18 10:01:44.875 INFO  [match]   room r-1051 created mode=ranked players=2
2026-12-18 10:02:10.517 INFO  [health]  cpu 23% mem 1.9 GiB sessions 148 rooms 37
2026-12-18 10:03:26.042 INFO  [store]   purchase ok user=qa-bot-07 item=bundle_winter
2026-12-18 10:04:58.390 INFO  [match]   room r-1051 finished winner=qa-bot-07 duration=03:14
2026-12-18 10:05:12.701 INFO  [auth]    session closed user=qa-bot-03 reason=logout
2026-12-18 10:06:40.266 INFO  [health]  cpu 21% mem 1.9 GiB sessions 151 rooms 38
"""
MANIFEST = {
    "build": "nightly-2412",
    "version": "1.8.42",
    "branch": "main",
    "commit": "8f3c2d1",
    "targets": ["win-x64", "linux-x64"],
    "checks": "passed",
}
ARCHIVES = {
    "artifacts/game-server-1.8.42-win-x64.zip": 48_234_496,
    "artifacts/game-server-1.8.42-linux-x64.tar.gz": 45_088_768,
    "symbols/game-server-1.8.42-symbols.zip": 12_582_912,
}


def build_tree(root):
    """Creates the demo files under root and returns nothing. Times are fixed for stable listings."""
    def stamp(path, clock):
        t = time.mktime(time.strptime("2026-12-18 " + clock, "%Y-%m-%d %H:%M"))
        os.utime(path, (t, t))

    nightly = root / NIGHTLY.lstrip("/")
    for folder in ("artifacts", "reports", "symbols"):
        (nightly / folder).mkdir(parents=True)
    for name, size in ARCHIVES.items():
        with open(nightly / name, "wb") as f:
            f.truncate(size)
    (nightly / "reports" / "smoke-test.html").write_text(
        "<!doctype html><title>Smoke suite</title>" + "<p>passed</p>" * 1200, encoding="utf-8")
    (nightly / "reports" / "unit-tests.xml").write_text(
        "<testsuites>" + '<testcase name="Login.Accepts"/>' * 7000 + "</testsuites>", encoding="utf-8")
    (nightly / "build.log").write_text(BUILD_LOG, encoding="utf-8", newline="\n")
    (nightly / "manifest.json").write_text(
        json.dumps(MANIFEST, indent=2) + "\n", encoding="utf-8", newline="\n")
    sums = ""
    for name in sorted(ARCHIVES):
        digest = hashlib.sha256((nightly / name).read_bytes()).hexdigest()
        sums += f"{digest}  {name}\n"
    (nightly / "checksums.txt").write_text(sums, encoding="utf-8", newline="\n")
    for path, clock in [("artifacts", "09:47"), ("reports", "09:46"), ("symbols", "09:47"),
                        ("build.log", "09:47"), ("checksums.txt", "09:47"), ("manifest.json", "09:47"),
                        ("reports/smoke-test.html", "09:46"), ("reports/unit-tests.xml", "09:43")]:
        stamp(nightly / path, clock)
    for name in ARCHIVES:
        stamp(nightly / name, "09:47")
    for release, clock in (("1.8.41", "18:20"), ("1.8.40", "17:55")):
        (root / "srv/builds" / release / "artifacts").mkdir(parents=True)
        stamp(root / "srv/builds" / release, clock)
    logs = root / "var/log/game-server"
    logs.mkdir(parents=True)
    (logs / "server.log").write_text(SERVER_LOG, encoding="utf-8", newline="\n")
    home = root / HOME.lstrip("/")
    home.mkdir(parents=True)
    (home / "deploy.sh").write_text("#!/bin/sh\n", encoding="utf-8", newline="\n")


async def main(base):
    root = base / "remote"
    build_tree(root)
    host = asyncssh.generate_private_key("ssh-ed25519")
    identity = asyncssh.generate_private_key("ssh-ed25519")
    identity.write_private_key(str(base / "identity"))
    public = identity.convert_to_public()

    class Server(asyncssh.SSHServer):
        def begin_auth(self, username):
            return True

        def public_key_auth_supported(self):
            return True

        def validate_public_key(self, username, key):
            return username == USER and key == public

    def local(path):
        return root / path.lstrip("/")

    def prompt(cwd):
        shown = "~" + cwd[len(HOME):] if cwd == HOME or cwd.startswith(HOME + "/") else cwd
        return (f"\x1b]7;file://{HOST}{quote(cwd)}\x07"
                f"\x1b[1;32m{USER}@{HOST}\x1b[0m:\x1b[1;34m{shown}\x1b[0m$ ")

    def human(size):
        if size < 1024:
            return str(size)
        for unit in "KMG":
            size /= 1024
            if size < 1024 or unit == "G":
                return f"{size:.1f}{unit}" if size < 10 else f"{-(-size // 1):.0f}{unit}"

    def listing(folder, long, readable=False):
        entries = sorted(local(folder).iterdir(), key=lambda p: p.name)
        def color(p):
            if p.is_dir():
                return f"\x1b[1;34m{p.name}\x1b[0m"
            if p.name.endswith((".zip", ".tar.gz")):
                return f"\x1b[1;31m{p.name}\x1b[0m"
            return p.name
        if not long:
            return "  ".join(color(p) for p in entries) + "\r\n"
        blocks = sum(4 if p.is_dir() else max(4, -(-p.stat().st_size // 4096) * 4) for p in entries)
        lines = [f"total {blocks}"]
        for p in entries:
            st = p.stat()
            mode = "drwxr-xr-x 2" if p.is_dir() else "-rw-r--r-- 1"
            size = 4096 if p.is_dir() else st.st_size
            shown = human(size) if readable else size
            stamp = time.strftime("%b %d %H:%M", time.localtime(st.st_mtime))
            lines.append(f"{mode} {USER} {USER} {shown:>9} {stamp} {color(p)}")
        return "\r\n".join(lines) + "\r\n"

    def run(line, cwd):
        """Returns (output, new cwd) for one command line."""
        words = line.split()
        if not words:
            return "", cwd
        command, args = words[0], words[1:]
        def resolve(arg):
            return posixpath.normpath(posixpath.join(cwd, arg.replace("~", HOME, 1)))
        if command == "cd":
            target = resolve(args[0]) if args else HOME
            if local(target).is_dir():
                return "", target
            return f"bash: cd: {args[0]}: No such file or directory\r\n", cwd
        if command == "ls":
            paths = [a for a in args if not a.startswith("-")]
            flags = "".join(a[1:] for a in args if a.startswith("-"))
            return listing(resolve(paths[0]) if paths else cwd, "l" in flags, "h" in flags), cwd
        if command in ("cat", "tail"):
            name = args[-1] if args else ""
            if not local(resolve(name)).is_file():
                return f"{command}: {name}: No such file or directory\r\n", cwd
            text = local(resolve(name)).read_text(encoding="utf-8").splitlines()
            if command == "tail":
                count = int(args[args.index("-n") + 1]) if "-n" in args else 10
                text = text[-count:]
            return "\r\n".join(text) + "\r\n", cwd
        if command == "sha256sum" and args[:1] == ["-c"]:
            sums = local(resolve(args[1])).read_text(encoding="utf-8").splitlines()
            return "".join(f"{line.split()[1]}: OK\r\n" for line in sums), cwd
        if command == "clear":
            return "\x1b[2J\x1b[H", cwd
        return f"bash: {command}: command not found\r\n", cwd

    async def shell(process):
        cwd = HOME
        process.stdout.write(
            "Welcome to Ubuntu 24.04.1 LTS (GNU/Linux 6.8.0-49-generic x86_64)\r\n\r\n"
            "Last login: Fri Dec 18 09:12:44 2026 from 10.20.1.15\r\n" + prompt(cwd))
        while True:
            try:
                line = await process.stdin.readline()
            except asyncssh.TerminalSizeChanged:
                continue
            if not line:
                break
            output, cwd = run(line.strip(), cwd)
            process.stdout.write(output + prompt(cwd))

    hold_at = ARCHIVES["artifacts/" + posixpath.basename(HELD)] * 42 // 100
    # RelayDesk reports download progress at most every 200 ms, so pace the held archive at 4 MB/s
    # to let the reported value reach the pause point.
    rate, paced = 4 * 1024 * 1024, {}

    class DemoFiles(asyncssh.SFTPServer):
        async def read(self, file_obj, offset, size):
            if os.fsdecode(file_obj.name).replace("\\", "/").endswith(HELD):
                loop = asyncio.get_running_loop()
                start = paced.setdefault("start", loop.time())
                await asyncio.sleep(max(0.0, start + offset / rate - loop.time()))
                while offset >= hold_at and not (base / "release").exists():
                    await asyncio.sleep(0.05)
            return super().read(file_obj, offset, size)

    # build-01.localhost resolves to both ::1 and 127.0.0.1, so listen on one fixed port on both.
    for port in range(25101, 25200):
        try:
            listener = await asyncssh.create_server(
                Server, ["127.0.0.1", "::1"], port, server_host_keys=[host], process_factory=shell,
                encryption_algs=["aes128-ctr"],
                sftp_factory=lambda channel: DemoFiles(channel, chroot=str(root)), encoding="utf-8")
            break
        except OSError:
            continue
    else:
        raise SystemExit("No free loopback port in 25101-25199.")
    (base / "ready.json").write_text(json.dumps({
        "port": port, "pin": host.get_fingerprint("sha256"),
        "key": str(base / "identity")}), encoding="utf-8")
    try:
        await asyncio.to_thread(sys.stdin.buffer.read, 1)
    finally:
        listener.close()
        await listener.wait_closed()

if __name__ == "__main__":
    asyncio.run(main(Path(sys.argv[1]).resolve()))
