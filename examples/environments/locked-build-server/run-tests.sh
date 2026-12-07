#!/usr/bin/env bash
# A VISE_TEST for a .NET solution: builds, then runs the test classes the agent names (all tests when it names none),
# each test project writing a JUnit file into VISE_RESULTS. Set it in ~/.vise-test-server.conf:
#   VISE_TEST="bash /home/builder/run-tests.sh"
# The JUnit logger is the JunitXml.TestLogger package in the test projects.
set -euo pipefail
dotnet build --nologo -v q -c Release

filter=()
if [ "$#" -gt 0 ]; then
  # Whole classes, as tests.selection.names "classes" promises the agent: Name~Class matches the class and its tests.
  joined=""
  for name in "$@"; do
    joined="${joined:+$joined|}FullyQualifiedName~$name"
  done
  filter=(--filter "$joined")
fi

dotnet test --nologo --no-build -c Release "${filter[@]}" \
  --logger "junit;LogFilePath=$VISE_RESULTS/{assembly}.xml"
