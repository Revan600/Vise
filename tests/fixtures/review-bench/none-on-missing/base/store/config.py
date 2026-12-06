import json


def load_rates(path):
    with open(path) as f:
        return json.load(f)
