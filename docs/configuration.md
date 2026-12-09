# Configuration

Three files, all JSON with comments and trailing commas allowed; property names match without case.

- `.vise/vise.json` - the project's configuration, under version control.
- `.vise/local.json` - this machine's settings over it, out of version control (`vise init` adds it to `.vise/.gitignore`).
  An object in `local.json` goes into the same object of `vise.json` key by key; a value or a list replaces it.
- `~/.vise/providers.json` - the models this machine may use. The Vise home is `VISE_HOME` when it is set.

Run `vise init --schema project` or `vise init --schema providers` for the built-in JSON Schemas, `vise init --apply -`
to merge validated JSON patches, `vise init provider` to manage providers, and `vise init --check --check-tests --json`
to validate everything before a run.

## .vise/vise.json

```jsonc
{
  "tests": {
    "command": "dotnet test {selection}",
    "selection": { "format": "--filter \"{items}\"", "item": "FullyQualifiedName~{name}", "separator": "|" },
    "results": { "format": "trx", "files": "**/*.trx" },
    "files": ["tests/**"]
  },
  "build": { "command": "dotnet build -c Release" },
  "review": { "provider": "reviewer-model" }
}
```

| Key | Default | Meaning |
|---|---|---|
| `environment` | `local` | Which of `environments` builds and tests the work; `vise run` and `vise continue` take another with `--environment <name>` (a CI job, say). |
| `environments.<name>.kind` | `local` | `local` (a folder of this machine), `script` (a script you provide) or `ssh` (a folder of another machine). |
| `environments.<name>.buildArea` | `.` | The folder the work is applied to while it builds and tests; relative to the project root, or a folder on the ssh host. A local folder other than the project itself must be a checkout of the project (a git worktree, say): before each build Vise brings it to the base the agent reads - the workspace's revision and the tracked files it changes - and leaves untracked build output as it is. A folder's lock is its own: environments that list the same folder take turns in it. |
| `environments.<name>.buildAreas` | `[]` | For `local`, instead of `buildArea`: several build folders, each a copy of the project with its own build output (a worktree each). Every build takes a free one, the one the run built in last when it is free, so parallel runs build side by side and wait only when all are busy; a session's later runs remember the area too. |
| `environments.<name>.watchSources` | `true` | `local`: source files the build writes (code generators) come into the work. Only from a run that built; files the version control ignores, binaries and `ignoreWritten` stay out. |
| `environments.<name>.ignoreWritten` | `[]` | `local`: globs of files a build writes that the work never takes. |
| `environments.<name>.script` | | `script`: how to start the script; `{session}`, `{environment}`, `{project}`, `{run}`, `{changes}`, `{results}` become this run's values. |
| `environments.<name>.host`, `port`, `user`, `keyFile`, `hostKey`, `sync` | `22`, ..., `none` | `ssh`: the machine; `hostKey` pins `SHA256:...`; `sync: manifest` brings the remote area to the project's base before each run. |
| `build.command` | | Run before the tests; its failure is a failed build. `timeoutMinutes` (30) and `silenceMinutes` (10) stop it. |
| `tests.command` | | The test command; `{selection}` becomes the names the agent asks for, or `defaultSelection`. |
| `tests.selection` | | How names become a selection: `format` around `{items}`, each `item` with `{name}`, joined by `separator`; `namePattern` limits what a name may hold; `names` says what the runner selects by: `any` (tests or classes, the default) or `classes` (whole classes only). |
| `tests.results.format` | `exit-code` | `exit-code`, `lines` (with `passPattern`, `failPattern`), `junit`, `trx` or `xunit` (with `files`, a glob of the result files). |
| `tests.files` | `[]` | Globs of test files: changes to them go through the `test-changes` gate. |
| `tests.baseCheck` | `true` | Before the first step, run the tests the brief names on the base, so failures that were there before are known. |
| `tests.assertionPattern`, `skipPattern`, `oppositePairs` | | What an assertion, a turned-off test and an inverted expectation look like. With the `test-changes` gate, a write that inverts an expectation says so in its answer at once; the gate then needs only the explanation. |
| `gates` | `red-tests`, `full-run`, `test-changes`, `do-not-touch`, `review` | What a done report must pass, in order. |
| `review.provider` | | The reviewer's provider; none means the work ends unreviewed. `rounds` (3): rounds before it ends blocked. `pack` (`true`): facts the harness collects for the reviewer. `continueSession` (`true`): keeps the blind reviewer's conversation across rounds of a session, sending only the delta diff since the previous round. `deltaPreloadChars` (`20000`): budget for preloading changed definitions of the round 2+ delta (`0` disables). The reviewer stays blind to the brief and report, except any `Out of scope` / `Do not touch` boundaries extracted from the brief. |
| `trees` | `{}` | Read-only reference trees overlaid into the workspace: mount path (relative to the workspace root, e.g. `third_party/blink`) to external folder (`~` and relative folders allowed). The agent and reviewer read them as workspace paths without changing them; workspace-wide `grep` and `files` leave them out until a path in or above the mount is given. |
| `code.fallbackEncodings` | `[]` | Encodings tried after UTF-8, such as `gb18030`. `cacheLimitMegabytes` (1024) caps the code index cache. |
| `prompts.includeRoots` | `[]` | Folders `@file.md` includes in briefs may read from; `maxDepth` (8), `maxChars` (400000). |
| `prompts.preloadChars` | `60000` | How much of what the brief names is read for the agent before its first step. |
| `prompts.preloadMapChars` | `4000` | The code map after it: definitions the preloaded lines use from other files, with signatures and line ranges; `0` for none. |
| `prompts.preloadMapCommonNames` | `3` | A name defined in more places than this is too common for the map to follow; `0` follows every name. |
| `prompts.terse` | `false` | Ask the model to keep its private reasoning short. |
| `prompts.batchNudge` | `false` | Remind the model to batch reads, greps and edits after single calls in a row. |
| `history.trim` | `window` | When old tool results become stubs, keeping the newest `keepTokens` (40000). `window`: only near the model's window, since a trim breaks the provider's cache (trimming to save money did not pay: at a 50x cache discount, keeping old results cached is cheaper than resending what follows them). A trim near the window frees at least half of `keepTokens` and lands that far below where the next one starts, taking the kept results too (never the last step's) when the older ones are not enough; when even that frees too little, the prompt is mostly what trims leave (reasoning, edits, the task), no trim is made and a note says so once: only `history.compact` shrinks such a prompt. `off`: never by choice. `true` and `false` mean `window` and `off`; `triggerTokens` and `minTokens` of older files are read and do nothing. `windowTokens` caps the provider's own `windowTokens` (0: no cap). Whatever the mode, a prompt the provider refuses as over its window is shrunk and sent once more. |
| `history.compact` | on | The last measure before the model's window, when trims leave too much: the model writes working notes once (plan, facts with `path:line`, cause, dead ends, decisions, open questions, next step; no tool calls), and the conversation goes on from the task, a state block Vise computes (files changed against the base, failing tests, test runs and verdicts, files and line ranges read), the notes and the last `tailTurns` (4) model turns within `tailTokens` (30000), without their reasoning unless `keepReasoning`. It starts after trims, when the prompt and the room for an answer still fill `windowShare` (0.95) of the window, and never before trims start; or when the provider refuses a prompt as over its window (after the cut that makes it fit). On a window of 1M that is about 960k, which few runs reach. Notes without every section are asked once more; two failed compactions, or a compacted prompt still near the start, end compacting for the run. A compaction costs a request for notes (20 to 60 seconds) and the reads the old turns held; with it on at the window less 30k, two runs at a 160k window cost more than two with trims alone. `enabled: false` turns it off. The conversation file keeps everything before a compaction; `vise continue` goes on from the compacted one. |
| `tools.disable` | `[]` | Built-in tools to leave out; a project tool of `.vise/tools/<name>.json` may take a freed name. |
| `tools.describe.<tool>` | | `description` replaces a tool's description, `note` is appended to it. |
| `tools.grep` | | `maxPerFile` (20), `budgetChars` (8000), `maxContext` (20), `maxLineChars` (300), `symbolCards` (`true`), `cardUses`, `cardMentions`, and `annotate` rules that name the block a match stands in. |
| `tools.read.outlineOverChars` | `12000` | A larger file read without a range answers with its outline, at most this long: over it, outline lines get shorter (summaries first, never past a name). |
| `tools.read.outlineLineChars` | `180` | The longest line of a `read` outline; a long signature is cut, a summary left out; `0` for no limit. |

Project languages for the code index go in `.vise/languages/*.yaml`; a file of a built-in language's name replaces it,
and one may `extends` another.

## ~/.vise/providers.json

```jsonc
{
  "providers": [
    { "name": "my-model", "api": "anthropic", "url": "https://api.anthropic.com/v1/messages", "model": "...",
      "effort": "high", "promptCache": true },
    { "name": "router", "api": "openAi", "url": "https://openrouter.ai/api/v1/chat/completions", "model": "...",
      "effort": "high", "routing": { "quantizations": ["fp8"] }, "maxConcurrent": 2 }
  ],
  "pool": { "switchAfter": 3, "cooldownMinutes": 15, "accountCooldownMinutes": 60 }
}
```

| Key | Default | Meaning |
|---|---|---|
| `name`, `api`, `url`, `model` | | The provider: `api` is `anthropic` (Messages) or `openAi` (chat completions). |
| `effort` | unset | `off`, `low`, `medium`, `high` or `max`: how hard the model reasons. Unset, no reasoning field is sent at all and the model reasons as its server does by default. |
| `thinking` | `auto` | Which field carries `effort`; leave it out. `auto` picks it by the API and server: Anthropic's API (`api.anthropic.com`) `adaptive`, DeepSeek's Anthropic endpoint `effort`, other Anthropic-style servers (Z.ai, ...) `budget`, OpenRouter `openRouter`, Google's API `reasoningEffort`, other OpenAI-style servers `standard`. A server that refuses the field it was sent (a 400 naming it) gets requests without it from then on, with a note in the journal. To force one: `none` (no field), `adaptive` (Claude: `thinking: {type: adaptive}` with `output_config.effort`; `off` is the lowest effort), `effort` (DeepSeek: thinking with `output_config.effort`), `budget` (thinking with a token budget from `effort`: 4000, 16000, 32000, kept below `maxTokens`), `openRouter` (`reasoning.effort`), `reasoningEffort` (Gemini's `reasoning_effort`; a call another model made gets Google's documented stand-in for its thought signature), `standard` (`reasoning_effort` low, medium or high; `max` sends high, `off` nothing). |
| `maxTokens` | `32000` | The most output tokens of one answer. |
| `windowTokens` | `0` | The model's context window in tokens, prompt and answer together (0: unknown). Near it old results are trimmed whatever it costs; a run whose `history.keepTokens` would fill it stops at its start. A prompt the provider refuses as over its window, known or not, is shrunk (old results first, then the end of the newest one) and sent once more; a window the provider names holds for the rest of the run. |
| `promptCache` | `false` | Anthropic: mark the system prompt and the newest message for the prompt cache, which the Anthropic API needs to cache at all. |
| `routing` | | Sent as OpenRouter's `provider` object; `routing.autoOrder` orders the upstreams that are up and pass the routing's filters (`ignore`, a blacklist of upstreams by slug such as `tenstorrent` or by tag such as `tenstorrent/fp8`; `quantizations`; `max_price`) by the cost of a typical run: `profile` gives its millions of `cacheRead`, `input` and `output` tokens, `take` (10) how many go into `order`; `by` (`cost`, `throughput` or `latency`) with `priceSlack` (how much more than the cheapest run, 0.2 being a fifth) puts the fastest of those within that price first; the prices are read at every run start unless `refreshHours` allows a saved order that old. With an `order` of several upstreams a run holds on to the one that answered it, whose cache has its prompt, and goes by the whole order again only after `pool.switchAfter` failures in a row there. The run's window is the held upstream's (OpenRouter's `context_length`; before one is held, the first's); a request by the whole order leaves out upstreams whose window the prompt and an answer of `maxTokens` no longer fit. |
| `keyEnv`, `keyFile`, `bearer`, `headers` | | Where the key comes from (else `~/.vise/keys/<name>`), whether it also goes as a bearer token, extra headers (cannot override `Authorization`, `x-api-key` or `User-Agent`, which Vise sets to `Vise/<version>`). A header's value may hold `{session}`, the session's id (the same for every request and run of the session, for providers that route and cache by conversation: OpenCode wants `"x-opencode-session": "{session}"`), `{guid}` (a new GUID per request), `{random}` or `{random:N}` (16 or N random hex characters). A reply whose usage carries `opencode` counts against the plan's allowance: its `cost` is not counted as money, and the allowance it used goes into the journal as `planUsedUsd`. |
| `price` | | USD per million tokens: `input`, `cacheRead`, `cacheWrite`, `output`; used when the provider reports no cost of its own. `peakUtc` (`"Mon-Fri 01:00-04:00,06:00-10:00"`, DeepSeek's peak hours) and `offPeakFactor` (0.5) price the hours outside it at that factor; a day range may wrap the week (`Fri-Mon`), a window may cross midnight (`22:00-02:00`) or end at `24:00`, and a spec that cannot be read is always peak. |
| `enabled`, `weight`, `reviewOnly` | `true`, `1`, `false` | Whether the pool may pick it, how often against the others, and whether it only reviews. |
| `maxConcurrent` | `0` | Runs of this machine on it at once (seats); 0 is no limit. |
| `rpm`, `tpm`, `rpd`, `tpmCountsCached` | `0`, `0`, `0`, `true` | Requests a minute, input tokens a minute, requests a UTC day (0: no limit), and whether cached tokens count toward `tpm`. |
| `pool.switchAfter` | `3` | Failed requests in a row after which a run moves to another provider with a free seat; the failed one cools down for every run of the machine (`cooldownMinutes`, or `accountCooldownMinutes` for a spent account). With nowhere to go, a passing failure is waited out. |
