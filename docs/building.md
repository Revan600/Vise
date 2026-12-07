# Building from source

## Prerequisites

- .NET SDK pinned in [global.json](../global.json)
- `git` on `PATH`
- `python3` or `python` on `PATH` (for tests that run external commands and the Native AOT smoke check)
- Node.js 20 or newer (for `dashboard/`)

## CLI (`.NET` / Native AOT)

Build and run the test suite:

```bash
dotnet build Vise.slnx -c Release
dotnet test --solution Vise.slnx -c Release --no-build
```

Set `VISE_TEST_REQUIRE_PYTHON=1` to fail instead of skipping command-execution tests when Python is missing.

Publish a self-contained Native AOT binary (`win-x64`, `linux-x64`, `osx-arm64`, ...):

```bash
dotnet publish src/Vise.Cli -c Release -r <rid> -o artifacts/vise
```

Run the end-to-end smoke check against the published binary (embedded languages, JSON, HTTP and journal against a local stub model):

```bash
python tools/ci/aot_smoke.py artifacts/vise/vise        # Linux / macOS
python tools/ci/aot_smoke.py artifacts/vise/vise.exe    # Windows
```

## Web panel (`dashboard/`)

```bash
cd dashboard
npm ci
npm run build
npm test
```
