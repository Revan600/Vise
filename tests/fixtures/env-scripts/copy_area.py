"""A script environment for tests and as an example: builds in a fresh copy of the project.

Reads Vise's run request (JSON) from standard input, copies the project (the current folder) to a temporary folder,
applies the work, runs the commands there in order until one fails, copies result files over, and prints the response
as one line of JSON. Protocol: Vise.Contracts.Extensions.ScriptEnvironmentProtocol, version 1.
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile

SKIP = {".git", ".vise", "bin", "obj"}

request = json.load(sys.stdin)
area = tempfile.mkdtemp(prefix="vise-script-area-")
results = os.path.join(area, ".results")
try:
    shutil.copytree(".", area, dirs_exist_ok=True, ignore=lambda d, names: [n for n in names if n in SKIP])
    shutil.copytree(request["changesDirectory"], area, dirs_exist_ok=True)
    for path in request["deleted"]:
        target = os.path.join(area, path)
        if os.path.exists(target):
            os.remove(target)
    os.makedirs(results, exist_ok=True)

    ran = []
    for command in request["commands"]:
        line = command["command"].replace("{results}", results)
        try:
            done = subprocess.run(line, shell=True, cwd=area, capture_output=True, text=True, timeout=command["timeoutSeconds"])
            ran.append({"command": command["command"], "exitCode": done.returncode, "end": "exited", "output": done.stdout + done.stderr})
        except subprocess.TimeoutExpired as e:
            ran.append({"command": command["command"], "exitCode": -1, "end": "timedOut", "output": str(e)})
        if ran[-1]["end"] != "exited" or ran[-1]["exitCode"] != 0:
            break

    shutil.copytree(results, request["resultsDirectory"], dirs_exist_ok=True)
    print(json.dumps({"protocol": 1, "commands": ran}))
finally:
    shutil.rmtree(area, ignore_errors=True)
