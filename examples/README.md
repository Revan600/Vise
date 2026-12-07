# Examples

Each folder answers one question. Every `vise.json` here loads on its own (a test checks it); to combine several,
merge their objects key by key, the way `.vise/local.json` goes over `.vise/vise.json`. The provider files go into
`~/.vise/providers.json`.

| I want to | Example | Goes to |
|---|---|---|
| build and test on a locked-down build machine | [environments/locked-build-server](environments/locked-build-server) | `.vise/vise.json`, `.vise/envs/`, the build machine |
| tell the agent the test runner takes whole classes | [tests/run-by-class](tests/run-by-class/vise.json) | `.vise/vise.json` |
| order the checks a report of done must pass | [gates](gates/vise.json) | `.vise/vise.json` |
| have grep say which data block a match is in | [grep/annotate-yaml](grep/annotate-yaml/vise.json) | `.vise/vise.json` |
| give the agent the project's own rules | [rules](rules/rules.md) | `.vise/rules.md` |
| add a tool of the project's own | [tools/data_lookup](tools/data_lookup/data_lookup.json) | `.vise/tools/` |
| pay the least for a model through OpenRouter | [providers/openrouter-cheapest.json](providers/openrouter-cheapest.json) | `~/.vise/providers.json` |
| get the fastest upstream at a fair price | [providers/openrouter-fastest-fair.json](providers/openrouter-fastest-fair.json) | `~/.vise/providers.json` |

## Locked-down build machine

`vise-remote-tests.ps1` is a script environment: Vise hands it the work, it hands back what the tests did. The build
machine runs `vise-test-server.sh` as the forced command of the key, so the key does nothing but `tips`, `run` and
`results`, and every word of a command is checked before it is used; a test name with `;`, `$(...)` or a path out of
the work folder is refused.

- The work goes as a thin git bundle: only the objects the machine lacks (a few hundred bytes for a change of one file).
- Each session has its own work tree there, kept between runs: parallel sessions never share one, builds stay
  incremental.
- A run clears its results first: a run that fails before its tests never hands back the last run's green results.

To set it up: a user on the build machine with a bare clone of the project (`VISE_REPO`), fetched from the project's
remote now and then (a cron job), so the commits the work starts from are there; `~/.vise-test-server.conf` with
`VISE_REPO`, `VISE_WORK` and `VISE_TEST` (for a .NET solution, `run-tests.sh` here); the key in `authorized_keys` with
`command="…/vise-test-server.sh"`. To try it without the forced command, pass
`-Server "bash ~/vise-test-server.sh"` to the script.

## Tests by class

With `tests.selection.names` at `classes`, `run_tests` tells the model the runner takes whole classes, and a name that
is no class in the test files (`Class.Method`, a method alone, a typo) is answered at once with the class to name.
Without it, such a name costs a whole build and a test run before the runner says it found nothing.

## Gates

The checks run in order and the first refusal sends the agent back, so the ones that run nothing go first: a report
the `test-changes` gate would refuse does not pay for a full run of the suite.

## grep in data files

A match in a YAML data file comes with the block it stands in (`<- branch rest_before_fight`), so the model knows
what it found without reading around it.

## Rules

`.vise/rules.md` goes into the system prompt under "Project rules". What pays off: a report format the reviewer can
check (`CAUSE`, `NEAR`, `NUMBERS`), learning why a line exists before changing it, a source for every number, and
neighbour tests for test data.

## A tool of the project's own

The description is what the model reads, so it teaches the cheap way to call: several fields with `select`, several
records with a list of ids, many questions in one `batch` call. Models copy the calls a description shows.

## OpenRouter

- Cost by profile: in a coding run of about 100 steps, nearly half of the bill is prompt tokens read from the cache.
  OpenRouter's own price sort weighs input and output only; `autoOrder` ranks upstreams by what such a run costs there.
- The prices are read at every run start: upstreams change them within hours (one doubled its prices between two runs
  three hours apart).
- A run holds on to the upstream that answered it, whose cache has its prompt; another upstream would bill the whole
  prompt anew.
- `ignore` takes out an upstream that is cheap on paper only: one that dropped its prompt cache about once a run cost
  10-15% more than its list price.
- `by: throughput` with `priceSlack` takes the fastest of those within a fair price. `fp4` lets in cheaper and faster
  upstreams; whether the model keeps its quality there is for your own runs to show.
