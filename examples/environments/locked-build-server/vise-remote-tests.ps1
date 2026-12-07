<#
.SYNOPSIS
  A Vise script environment: builds and tests the agent's work on a build machine that accepts one command over ssh.

.DESCRIPTION
  The work becomes a commit on HEAD, made in a private index (the branch and the real index stay untouched), and goes
  to the build machine as a thin git bundle: only the objects it does not have yet. The machine runs
  vise-test-server.sh as the forced command of the key, so the key can do nothing else: it checks the commit out in
  this session's own work tree (parallel sessions never share one, and builds stay incremental), runs the tests, and
  hands back their JUnit files.

  In .vise/vise.json (see vise.json next to this file):
    powershell -NoProfile -ExecutionPolicy Bypass -File .vise/envs/vise-remote-tests.ps1 -Session {session} -Target builder@build-host -Key ~/.ssh/vise_build

  Needs only git, ssh and tar (all in Windows 10 and later; Windows PowerShell 5.1 or PowerShell 7).
  Protocol: Vise reads one JSON request on standard input and expects one JSON answer on standard output
  (Vise.Contracts.Extensions.ScriptEnvironmentProtocol, version 1).
#>
param(
    [Parameter(Mandatory = $true)][string]$Session,
    [Parameter(Mandatory = $true)][string]$Target,
    [Parameter(Mandatory = $true)][string]$Key,
    # Where the key has no forced command (a trial), how to start the server script, e.g. "bash ~/vise-test-server.sh".
    [string]$Server = ""
)
$ErrorActionPreference = "Stop"
$State = Join-Path ".vise" (Join-Path "cache" "remote-tests")
$BundleRef = "refs/vise/run"
$Utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::InputEncoding = $Utf8
[Console]::OutputEncoding = $Utf8
if ($Key.StartsWith("~")) { $Key = Join-Path $HOME $Key.Substring(1).TrimStart('/', '\') }

# One argument as the Windows command line reads it back.
function Format-Arg([string]$a) {
    if ($a -ne "" -and $a -notmatch '[\s"]') { return $a }
    $escaped = [regex]::Replace($a, '(\\*)"', { param($m) $m.Groups[1].Value * 2 + '\"' })
    $escaped = [regex]::Replace($escaped, '(\\+)$', { param($m) $m.Groups[1].Value * 2 })
    return '"' + $escaped + '"'
}

# Runs a program without a shell; standard input and output are bytes, so a bundle or a tar passes intact.
function Invoke-Native([string]$exe, [string[]]$arguments, [byte[]]$stdin = $null, [hashtable]$environment = @{}, [int]$timeoutSec = 0) {
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $exe
    $start.Arguments = ($arguments | ForEach-Object { Format-Arg $_ }) -join " "
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($name in $environment.Keys) { $start.EnvironmentVariables[$name] = $environment[$name] }
    $process = [System.Diagnostics.Process]::Start($start)
    $out = New-Object System.IO.MemoryStream
    $err = New-Object System.IO.MemoryStream
    $reading = @($process.StandardOutput.BaseStream.CopyToAsync($out), $process.StandardError.BaseStream.CopyToAsync($err))
    if ($stdin) { $process.StandardInput.BaseStream.Write($stdin, 0, $stdin.Length) }
    $process.StandardInput.Close()
    $timedOut = $false
    if ($timeoutSec -gt 0 -and -not $process.WaitForExit($timeoutSec * 1000)) { $process.Kill(); $timedOut = $true }
    $process.WaitForExit()
    [System.Threading.Tasks.Task]::WaitAll($reading)
    return [pscustomobject]@{
        Exit = $process.ExitCode; TimedOut = $timedOut; Bytes = $out.ToArray()
        Out = $Utf8.GetString($out.ToArray()); Err = $Utf8.GetString($err.ToArray())
    }
}

function Invoke-Git([string[]]$arguments, [string]$stdin = $null, [hashtable]$environment = @{}) {
    $bytes = if ($null -ne $stdin) { $Utf8.GetBytes($stdin) } else { $null }
    $done = Invoke-Native "git" $arguments $bytes $environment
    if ($done.Exit -ne 0) { throw "git $($arguments -join ' '): $($done.Err.Trim())" }
    return $done.Out.Trim()
}

# BatchMode: a missing key fails at once instead of waiting for a password; the keep-alives notice a dead link.
function Invoke-Ssh([string]$remote, [byte[]]$stdin = $null, [int]$timeoutSec = 0) {
    $line = if ($Server) { "$Server $remote" } else { $remote }
    $options = @("-i", $Key, "-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "ConnectTimeout=10",
        "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=4", $Target, $line)
    return Invoke-Native "ssh" $options $stdin @{} $timeoutSec
}

# The work as a commit whose parent is HEAD, built in a private index.
function New-Snapshot($request) {
    New-Item -ItemType Directory -Force -Path $State | Out-Null
    $index = @{ GIT_INDEX_FILE = (Join-Path (Resolve-Path $State) "index") }
    Invoke-Git @("read-tree", "HEAD") $null $index | Out-Null
    $changes = $request.changesDirectory
    $entries = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $changes) {
        foreach ($file in Get-ChildItem -LiteralPath $changes -Recurse -File) {
            $path = $file.FullName.Substring((Resolve-Path -LiteralPath $changes).Path.Length).TrimStart('\', '/').Replace('\', '/')
            $blob = Invoke-Git @("hash-object", "-w", "--path", $path, $file.FullName)
            $staged = Invoke-Git @("ls-files", "-s", "--", $path) $null $index
            $mode = if ($staged) { $staged.Split(" ")[0] } else { "100644" }
            $entries.Add("$mode $blob`t$path")
        }
    }
    foreach ($path in $request.deleted) { $entries.Add("0 $('0' * 40)`t$path") }
    if ($entries.Count -gt 0) { Invoke-Git @("update-index", "--index-info") (($entries -join "`n") + "`n") $index | Out-Null }
    $tree = Invoke-Git @("write-tree") $null $index
    $base = Invoke-Git @("rev-parse", "HEAD")
    return Invoke-Git @("commit-tree", $tree, "-p", $base, "-m", "vise run")
}

# A thin bundle of head against the commits the server has; empty when it has head already.
function New-Bundle([string]$head) {
    $tips = Invoke-Ssh "tips" $null 60
    if ($tips.Exit -ne 0) { throw "build machine unreachable: $($tips.Err.Trim())" }
    $candidates = @($tips.Out -split '\s+' | Where-Object { $_ -match '^[0-9a-f]{40}$' })
    $known = @()
    if ($candidates.Count -gt 0) {
        $check = Invoke-Git @("cat-file", "--batch-check=%(objectname) %(objecttype)") (($candidates -join "`n") + "`n")
        $known = @($check -split "`n" | Where-Object { $_.Trim().EndsWith(" commit") } | ForEach-Object { $_.Split(" ")[0] })
    }
    Invoke-Git @("update-ref", $BundleRef, $head) | Out-Null
    $path = Join-Path $State "run.bundle"
    try {
        $revs = $BundleRef + "`n" + (($known | ForEach-Object { "^$_`n" }) -join "")
        $done = Invoke-Native "git" @("bundle", "create", "--quiet", $path, "--stdin") $Utf8.GetBytes($revs)
        if ($done.Exit -ne 0) {
            if ($done.Err -match "empty bundle") { return ,([byte[]]@()) }
            throw "git bundle: $($done.Err.Trim())"
        }
        # The comma keeps PowerShell from unrolling the bytes into the pipeline.
        return ,([System.IO.File]::ReadAllBytes((Resolve-Path $path)))
    }
    finally {
        Invoke-Git @("update-ref", "-d", $BundleRef) | Out-Null
    }
}

# `test [name ...]`: the server runs its test command with those names; its JUnit files come back to the results folder.
function Invoke-One($request, $command, [string]$workspace, [string]$head, [byte[]]$data) {
    $words = @($command.command -split '\s+' | Where-Object { $_ })
    if ($words.Count -eq 0 -or $words[0] -ne "test") {
        return [ordered]@{ command = $command.command; exitCode = 2; end = "exited"; output = "this environment runs ``test [name ...]``" }
    }

    $remote = (@("run", $workspace, $head) + @($words | Select-Object -Skip 1)) -join " "
    $done = Invoke-Ssh $remote $data $command.timeoutSeconds
    $output = $done.Out + $done.Err
    if ($done.TimedOut) { return [ordered]@{ command = $command.command; exitCode = -1; end = "timedOut"; output = $output } }

    $archive = Invoke-Ssh "results $workspace" $null 120
    if ($archive.Exit -eq 0 -and $archive.Bytes.Length -gt 0) {
        New-Item -ItemType Directory -Force -Path $request.resultsDirectory | Out-Null
        $tar = Join-Path $State "results.tar"
        [System.IO.File]::WriteAllBytes((Join-Path (Resolve-Path $State) "results.tar"), $archive.Bytes)
        $unpacked = Invoke-Native "tar" @("-xf", (Resolve-Path $tar).Path, "-C", $request.resultsDirectory)
        if ($unpacked.Exit -ne 0) { $output += "`n[the test results could not be unpacked: $($unpacked.Err.Trim())]" }
    }

    return [ordered]@{ command = $command.command; exitCode = $done.Exit; end = "exited"; output = $output }
}

$request = [Console]::In.ReadToEnd() | ConvertFrom-Json
$head = New-Snapshot $request
$data = New-Bundle $head
# The session's own work tree on the build machine: letters, digits and dashes only, as the server checks.
$workspace = "vise-" + ([regex]::Replace($Session.ToLowerInvariant(), '[^a-z0-9-]', '-'))
if ($workspace.Length -gt 59) { $workspace = $workspace.Substring(0, 59) }
[Console]::Error.WriteLine("remote-tests: $head in $workspace, bundle $($data.Length) bytes")
$ran = New-Object System.Collections.Generic.List[object]
foreach ($command in $request.commands) {
    $result = Invoke-One $request $command $workspace $head $data
    $ran.Add($result)
    if ($result.end -ne "exited" -or $result.exitCode -ne 0) { break }
}
[Console]::Out.Write((ConvertTo-Json -Compress -Depth 5 ([ordered]@{ protocol = 1; commands = $ran.ToArray() })))
