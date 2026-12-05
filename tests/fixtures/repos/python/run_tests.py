"""Runs the unittest suite and prints one line per test: PASS <name> or FAIL <name>: <message>.

usage: python run_tests.py [test name substring ...]
"""
import sys
import unittest

sys.path.insert(0, ".")
suite = unittest.defaultTestLoader.discover("tests")


def tests(s):
    for item in s:
        if isinstance(item, unittest.TestSuite):
            yield from tests(item)
        else:
            yield item


selected = [t for t in tests(suite) if not sys.argv[1:] or any(name in t.id() for name in sys.argv[1:])]
failed = False
for test in selected:
    result = unittest.TestResult()
    test.run(result)
    problems = result.failures + result.errors
    if problems:
        failed = True
        message = problems[0][1].strip().splitlines()[-1]
        print(f"FAIL {test.id()}: {message}")
    else:
        print(f"PASS {test.id()}")
sys.exit(1 if failed else 0)
