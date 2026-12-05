"""A script environment for tests: runs nothing and reports its arguments and the request's session and environment."""
import json
import sys

request = json.load(sys.stdin)
output = " ".join(sys.argv[1:]) + f" | {request['session']} {request['environment']}"
print(json.dumps({"protocol": 1, "commands": [{"command": "args", "exitCode": 0, "end": "exited", "output": output}]}))
