"""An isolated SSH PTY and SFTP fixture. No operating-system shell is launched."""
import asyncio
import json
import os
import sys
from pathlib import Path
import asyncssh

async def main(base):
    root = base / "remote"
    root.mkdir()
    (root / "한글 폴더").mkdir()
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
            return username == "fixture" and key == public

    async def shell(process):
        if not process.term_type:
            process.exit(1)
            return
        process.stdout.write("\x1b]7;file://localhost/ready\x07")
        while True:
            try:
                line = await process.stdin.readline()
            except asyncssh.TerminalSizeChanged:
                continue
            if not line:
                break
            line = line.rstrip("\r\n")
            if line == "한글 확인":
                process.stdout.write("\x1b]7;file://localhost/echo-ok\x07")
            elif line == "size":
                process.stdout.write(f"\x1b]7;file://localhost/{process.term_size[0]}x{process.term_size[1]}\x07")
            elif line == "abort-after-output":
                process.stdout.write("output\r\n" * 32768)
                await process.stdout.drain()
                process.channel.get_connection().abort()
                return
            elif line == "flood":
                for _ in range(120):
                    process.stdout.write("출력 확인 abcdefghijklmnopqrstuvwxyz\r\n" * 100)
                    await process.stdout.drain()
                process.stdout.write("\x1b]7;file://localhost/flood-ok\x07")
            elif line == "replay":
                async def replay():
                    loop = asyncio.get_running_loop()
                    until = loop.time() + 600
                    while loop.time() < until:
                        process.stdout.write("출력 확인 abcdefghijklmnopqrstuvwxyz\r\n" * 100)
                        await process.stdout.drain()
                        await asyncio.sleep(0.1)
                    process.stdout.write("\x1b]7;file://localhost/replay-done\x07")
                replay_task = asyncio.create_task(replay())
            elif line.startswith("ping-"):
                process.stdout.write(f"\x1b]7;file://localhost/{line}\x07")

    class FixtureFiles(asyncssh.SFTPServer):
        async def read(self, file_obj, offset, size):
            if Path(os.fsdecode(file_obj.name)).name == "held-download":
                (base / "reading").touch()
                while not (base / "release").exists():
                    await asyncio.sleep(0.02)
            return super().read(file_obj, offset, size)

    def open_files(channel):
        counter = base / "count-sftp-opens"
        if counter.exists():
            with counter.open("a", encoding="ascii") as samples:
                samples.write("1\n")
        return FixtureFiles(channel, chroot=str(root))

    listener = await asyncssh.create_server(
        Server, "127.0.0.1", 0, server_host_keys=[host], process_factory=shell, encryption_algs=["aes128-ctr"],
        sftp_factory=open_files, encoding="utf-8")
    (base / "ready.json").write_text(json.dumps({
        "port": listener.get_port(), "pin": host.get_fingerprint("sha256"),
        "key": str(base / "identity")}), encoding="utf-8")
    (base / "known_hosts").write_bytes(
        f"[127.0.0.1]:{listener.get_port()} ".encode() + host.export_public_key())
    try:
        await asyncio.to_thread(sys.stdin.buffer.read, 1)
    finally:
        listener.close()
        await listener.wait_closed()

if __name__ == "__main__":
    asyncio.run(main(Path(sys.argv[1]).resolve()))

