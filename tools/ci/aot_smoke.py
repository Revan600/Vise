"""A Native AOT binary does a whole run: init, a research question to a stub model, a journal that ends ok.

Usage: python aot_smoke.py <path to vise>
The stub answers every request with one text; nothing leaves the machine.
"""
import http.server
import json
import os
import subprocess
import sys
import tempfile
import threading
from pathlib import Path

REPLY = {
    "id": "gen-smoke",
    "choices": [{"finish_reason": "stop", "message": {"role": "assistant", "content": "# The shop has one function, total\n\n## Answer\n`shop.py` defines `total(items)` returning `sum(items)`.\n"}}],
    "usage": {"prompt_tokens": 100, "completion_tokens": 10},
}


class Stub(http.server.BaseHTTPRequestHandler):
    requests = 0

    def do_POST(self):
        self.rfile.read(int(self.headers.get("content-length", "0")))
        Stub.requests += 1
        body = json.dumps(REPLY).encode()
        self.send_response(200)
        self.send_header("content-type", "application/json")
        self.send_header("content-length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


def run(vise, *args, cwd, env):
    done = subprocess.run([vise, *args], cwd=cwd, env=env, capture_output=True, text=True, timeout=300)
    print(f"$ vise {' '.join(args)} -> {done.returncode}\n{done.stdout}{done.stderr}")
    if done.returncode != 0:
        sys.exit(f"vise {args[0]} failed")
    return done


def main():
    vise = str(Path(sys.argv[1]).resolve())
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Stub)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    with tempfile.TemporaryDirectory() as temp:
        home = Path(temp, "home")
        (home / "keys").mkdir(parents=True)
        (home / "keys" / "stub").write_text("smoke-key")
        (home / "providers.json").write_text(json.dumps({"providers": [
            {"name": "stub", "api": "openAi", "url": f"http://127.0.0.1:{server.server_port}/v1/chat/completions", "model": "stub"},
        ]}))
        work = Path(temp, "work")
        work.mkdir()
        (work / "shop.py").write_text("def total(items):\n    return sum(items)\n")
        (work / "brief.md").write_text("What does `shop.py` do?\n")
        env = {**os.environ, "VISE_HOME": str(home)}
        subprocess.run(["git", "init", "-q"], cwd=work, check=True)

        run(vise, "--version", cwd=work, env=env)
        run(vise, "init", "--workspace", str(work), cwd=work, env=env)
        if not (work / ".vise" / ".gitignore").exists():
            sys.exit("init made no .vise/.gitignore")
        git = ["git", "-c", "user.name=smoke", "-c", "user.email=smoke@localhost", "-c", "commit.gpgsign=false"]
        subprocess.run(["git", "add", "-A"], cwd=work, check=True)
        subprocess.run([*git, "commit", "-q", "-m", "base"], cwd=work, check=True)
        run(vise, "research", "--zone", "smoke", "--brief", str(work / "brief.md"), "--provider", "stub", "--workspace", str(work), cwd=work, env=env)

        journals = [j for j in (work / ".vise" / "sessions" / "smoke").glob("*.jsonl") if not j.name.endswith(".transcript.jsonl")]
        events = [json.loads(line) for j in journals for line in j.read_text().splitlines() if line.strip()]
        ends = [e for e in events if e.get("type") == "runner_end"]
        if Stub.requests == 0 or not ends or ends[-1].get("status") != "ok":
            sys.exit(f"the run did not end ok: {Stub.requests} request(s), ends {ends}")
        print(f"smoke ok: {Stub.requests} request(s), {len(events)} events, ended {ends[-1]['status']}")
    server.shutdown()


if __name__ == "__main__":
    main()
