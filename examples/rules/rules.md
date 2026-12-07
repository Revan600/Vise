### How to solve the task
- Report `CAUSE:` (one sentence, `file:line`), `NEAR:` (what else reads the same code and how you checked it) and
  `NUMBERS:` (every new number and where it comes from: a source file, the data, a measurement; or `none`). A number
  without a source sends the work back.
- Before you change a line, learn why it is there (`why`, `log_search`, `commit_info` with `path`) and keep that case
  as a neighbour test.
- Your report of done is checked by a run of the whole suite on your work merged into the current main. Find the tests
  that read the code you change before you report (NEAR), run them yourself, and fix what they show.
- Fix the cause, not the symptom. A fallback, retry or pause only when the cause is named and cannot be removed.
- A number lives where it is already declared; no numbers by eye. Check every formula at its edges: 0, the maximum,
  saturation, empty data.
- Test data (`data/**/*-checks.yaml`): every case has a neighbour that changes exactly one input and expects something
  different; write them from the requirement and real data, not from what the code prints.
- One cause per change, at most ~500 changed lines outside tests. Something else you find on the way: name it in the
  report, do not fix it here.

### Code on the hot path (a change that breaks this is not merged)
- Request handlers and the main loop allocate nothing per call in steady state: no LINQ, no new collections, closures
  or strings; reuse buffers. A test counts the bytes; the budget only goes down.
- A cache is keyed by all of its inputs, never by a timer, and has a test: one input changes, it recomputes; the same
  inputs, it does not.
- Tests never measure wall time: check speed by call counts or search sizes.

### Hard rules
- English only in code, comments and tests. Files in UTF-8.
- Commits carry no attribution lines.
