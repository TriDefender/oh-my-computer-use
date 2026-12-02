# Standalone A protocol boundary: clean build + every suite + sanitized receipt.
#
#   pwsh -File omo-pip\qa\a-boundary.ps1                 # green: the worktree sources
#   pwsh -File omo-pip\qa\a-boundary.ps1 -Red            # red: the SAME test sources against baseline 4e2f217
#   -Receipts <dir>   also write <dir>\a-boundary-{red|green}.txt
#   -Work <dir>       build directory (default %TEMP%\opencode\cua-a-standalone)
#
# No live host, no GUI, no production pipe, no config, no credentials, no
# OpenCode CLI. Every build goes to a fresh directory; nothing is deployed and
# no process is stopped by name. The only processes started are the bridge
# executables built here, stopped by their own handle by the test.
param(
    [switch]$Red,
    [string]$Work = (Join-Path $env:TEMP 'opencode\cua-a-standalone'),
    [string]$Receipts = ''
)
$ErrorActionPreference = 'Continue'
# PSScriptRoot is omo-pip\qa itself.
$Qa = $PSScriptRoot
$Repo = Split-Path -Parent $Qa
$Baseline = '4e2f217'
$Csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$Run = Join-Path $Work ('run-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$Bin = Join-Path $Run 'bin'
# Production sources live in omo-pip, the tests in omo-pip\qa.
$Src = $Repo

# Baseline sources for the red run: the committed tree, never the dirty main checkout.
if ($Red) {
    $Src = Join-Path $Run 'baseline'
    New-Item -ItemType Directory -Force -Path $Src | Out-Null
    foreach ($file in @('pip-host.cs', 'pip-ipc.cs', 'input-gate.cs', 'pip-drag.cs', 'pip-pointer.cs', 'pip-natural.cs', 'natural-input.cs', 'pip-mcp.cs', 'mode-contract.cs')) {
        # Byte for byte (a redirect, never a decoded PowerShell string), so the baseline compiles exactly as committed.
        $target = Join-Path $Src $file
        & cmd /c "git -C `"$Repo`" show ${Baseline}:omo-pip/$file > `"$target`" 2>nul"
        if ((Test-Path $target) -and (Get-Item $target).Length -eq 0) { Remove-Item $target }
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $Src 'qa') | Out-Null
    foreach ($file in @('mcp-image-test.cs', 'drag-plan-test.cs', 'input-gate-test.cs', 'natural-input-test.cs', 'mode-contract-test.cs', 'host-boundary-test.cs', 'mcp-boundary-test.cs', 'wait-for-test.cs', 'uia-commands-test.cs')) {
        Copy-Item (Join-Path $Qa $file) (Join-Path $Src "qa\$file")
    }
}
New-Item -ItemType Directory -Force -Path $Bin | Out-Null

$script:steps = New-Object System.Collections.ArrayList
$script:log = New-Object System.Text.StringBuilder

function Sanitize([string]$text) {
    if ($null -eq $text) { return '' }
    $t = $text -replace [regex]::Escape($Run), '<RUN>'
    $t = $t -replace [regex]::Escape($Work), '<WORK>'
    $t = $t -replace [regex]::Escape($env:TEMP), '<TEMP>'
    $t = $t -replace [regex]::Escape($env:USERPROFILE), '<USER>'
    $t = $t -replace [regex]::Escape($env:USERNAME), '<USER>'
    return $t
}

function Step([string]$name, [string]$kind, [scriptblock]$body) {
    $out = ''
    $code = 0
    try {
        $out = (& $body 2>&1 | Out-String)
        $code = $LASTEXITCODE
    } catch {
        $out = "EXCEPTION: $_"
        $code = -1
    }
    $lines = @($out -split "`r?`n" | Where-Object { $_.Length -gt 0 })
    $fails = @($lines | Where-Object { $_ -match '^(FAIL|   )' })
    $summary = if ($lines.Count -gt 0) { $lines[-1] } else { '' }
    $ok = ($code -eq 0)
    [void]$script:steps.Add([pscustomobject]@{ name = $name; kind = $kind; exit = $code; ok = $ok; summary = (Sanitize $summary); fails = @($fails | Select-Object -First 6 | ForEach-Object { Sanitize $_ }) })
    [void]$script:log.AppendLine(("== {0} [{1}] exit={2} {3}" -f $name, $kind, $code, $(if ($ok) { 'OK' } else { 'FAILED' })))
    [void]$script:log.AppendLine((Sanitize ($lines -join "`n")))
    return $ok
}

function Build([string]$name, [string]$out, [string[]]$sources, [string]$flags) {
    # mode-contract.cs does not exist in the baseline: a suite that needs it then fails to compile, which is the red result.
    $paths = @($sources | ForEach-Object { if ([IO.Path]::IsPathRooted($_)) { $_ } else { Join-Path $Src $_ } } | Where-Object { (Split-Path -Leaf $_) -ne 'mode-contract.cs' -or (Test-Path $_) })
    $extra = @($flags.Split(' ') | Where-Object { $_ })
    $target = Join-Path $Bin $out
    Step $name 'build' { & $Csc /nologo /warnaserror+ /nowarn:0649 /codepage:65001 "/out:$target" $extra $paths }
}

# UIAutomationClient, UIAutomationTypes and WindowsBase ship in the GAC only
# (same resolver as qa\build-uia.ps1: bare-name /r: fails CS0006 for them).
function Resolve-Gac([string]$name) {
    $hit = Get-ChildItem -Path (Join-Path $env:windir "Microsoft.NET\assembly\GAC_MSIL\$name") -Recurse -Filter "$name.dll" -ErrorAction Stop |
        Sort-Object -Property FullName | Select-Object -First 1
    if ($null -eq $hit) { throw "$name.dll not found in the GAC" }
    $hit.FullName
}

# Every production source the host compiles from. The human child-session input
# (human-dispatch.cs, pip-human-host.cs, human-guard.cs, human-keyboard.cs,
# paced-typing.cs, grapheme-data.cs, session-identity.cs) is part of the host:
# pip-host.cs and pip-natural.cs reference HostModeDecision and ActionContext.
$hostSources = @('pip-host.cs', 'pip-ipc.cs', 'input-gate.cs', 'pip-drag.cs', 'pip-pointer.cs', 'pip-natural.cs', 'natural-input.cs',
    'human-dispatch.cs', 'pip-human-host.cs', 'human-guard.cs', 'human-keyboard.cs', 'paced-typing.cs', 'grapheme-data.cs', 'session-identity.cs')
$winforms = '/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Core.dll'
$ui = '/r:System.Web.Extensions.dll /r:System.Core.dll'

$bridge = Join-Path $Bin 'omo-pip-mcp3.exe'
$dump = Join-Path $Run 'schema-dump'

# ---- builds --------------------------------------------------------------------------
Build 'bridge omo-pip-mcp3.exe' 'omo-pip-mcp3.exe' @('pip-mcp.cs', 'mode-contract.cs') $ui | Out-Null
Build 'host omo-pip-keep.exe' 'omo-pip-keep.exe' ($hostSources + @('mode-contract.cs')) "/target:winexe $winforms" | Out-Null
Build 'mode-contract-test' 'mode-contract-test.exe' @('mode-contract.cs', 'qa/mode-contract-test.cs') $ui | Out-Null
Build 'host-boundary-test' 'host-boundary-test.exe' ($hostSources + @('mode-contract.cs', 'qa/host-boundary-test.cs')) ($winforms + ' /main:HostBoundaryTest') | Out-Null
if (-not $Red) {
    Build 'host-mode-dispatch-test' 'host-mode-dispatch-test.exe' ($hostSources + @('mode-contract.cs', 'qa/host-mode-dispatch-test.cs')) ($winforms + ' /main:HostModeDispatchTest') | Out-Null
    Build 'host-route-test' 'host-route-test.exe' ($hostSources + @('mode-contract.cs', 'qa/host-route-test.cs')) ($winforms + ' /main:HostRouteTest') | Out-Null
}
Build 'mcp-boundary-test' 'mcp-boundary-test.exe' @('pip-mcp.cs', 'mode-contract.cs', 'qa/mcp-boundary-test.cs') ($ui + ' /main:McpBoundaryTest') | Out-Null
Build 'wait-for-test' 'wait-for-test.exe' @('pip-mcp.cs', 'mode-contract.cs', 'qa/wait-for-test.cs') ($ui + ' /main:WaitForTest') | Out-Null
# Helper-side suite: drives pip-uia.cs internals (reflection) in-process.
$gacRefs = '/r:' + (Resolve-Gac 'UIAutomationClient') + ' /r:' + (Resolve-Gac 'UIAutomationTypes') + ' /r:' + (Resolve-Gac 'WindowsBase')
Build 'uia-commands-test' 'uia-commands-test.exe' @('pip-uia.cs', 'session-identity.cs', 'qa/uia-commands-test.cs') ("/r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll $gacRefs /main:UiaCommandsTest") | Out-Null
Build 'mcp-image-test (legacy suite)' 'mcp-image-test.exe' @('pip-mcp.cs', 'mode-contract.cs', 'qa/mcp-image-test.cs') ($ui + ' /main:PipMcpImageTest') | Out-Null
Build 'drag-plan-test (legacy suite)' 'drag-plan-test.exe' ($hostSources + @('mode-contract.cs', 'qa/drag-plan-test.cs')) ($winforms + ' /main:PipDragPlanTest') | Out-Null
Build 'input-gate-test (legacy suite)' 'input-gate-test.exe' @('input-gate.cs', 'qa/input-gate-test.cs') '' | Out-Null
Build 'natural-input-test (legacy suite)' 'natural-input-test.exe' @('natural-input.cs', 'qa/natural-input-test.cs') '/r:System.Drawing.dll' | Out-Null

# ---- suites ------------------------------------------------------------------------------
# uia-commands-test is a Tier-1 suite and CAN run in the console session (it
# drives the helper internals in-process, no WTS child session, no pipe) - that
# is the point. Unlike the other suites it DOES need a real desktop session:
# it spawns a plain Win32 fixture window and reads desktop metrics/screen.
$suites = @('mode-contract-test', 'host-boundary-test', 'mcp-image-test', 'drag-plan-test', 'input-gate-test', 'natural-input-test', 'wait-for-test', 'uia-commands-test')
if (-not $Red) { $suites += @('host-mode-dispatch-test', 'host-route-test') }
foreach ($suite in $suites) {
    $exe = Join-Path $Bin "$suite.exe"
    if (Test-Path $exe) { Step $suite 'test' { & $exe } | Out-Null }
}
if (Test-Path $bridge) {
    if ($Red) {
        # The baseline executable does not implement --pipe:<guid>. Never
        # start it with test traffic: it may connect to the deployed host.
        Step 'mcp-boundary-test (baseline in memory, GUID pipe only)' 'test' { & (Join-Path $Bin 'mcp-boundary-test.exe') } | Out-Null
    } else {
        Step 'mcp-boundary-test (bridge in memory + real stdio exe, two concurrent clients, fake old/modern hosts)' 'test' { & (Join-Path $Bin 'mcp-boundary-test.exe') $bridge $dump } | Out-Null
    }
    if (Test-Path (Join-Path $dump 'tools.json')) {
        Step 'schema-evaluate.py (published tools/list under jsonschema drafts 7 and 2020-12)' 'test' { python (Join-Path $Qa 'schema-evaluate.py') $dump } | Out-Null
    } else {
        [void]$script:steps.Add([pscustomobject]@{ name = 'schema-evaluate.py'; kind = 'test'; exit = -1; ok = $false; summary = 'no schema dump was written'; fails = @() })
    }
}

# ---- receipt ------------------------------------------------------------------------------
$modeName = if ($Red) { 'RED (test sources against baseline ' + $Baseline + ')' } else { 'GREEN (worktree sources)' }
$failedSteps = @($script:steps | Where-Object { -not $_.ok }).Count
$text = New-Object System.Text.StringBuilder
[void]$text.AppendLine("omo-pip standalone A boundary receipt: $modeName")
[void]$text.AppendLine("date: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  csc: $((Get-Item $Csc).VersionInfo.FileVersion)  python: $(python --version 2>&1)")
[void]$text.AppendLine("sources: $(if ($Red) { 'git show ' + $Baseline + ':omo-pip/*' } else { 'worktree omo-pip' })")
[void]$text.AppendLine('')
foreach ($s in $script:steps) {
    [void]$text.AppendLine(("[{0}] {1,-6} exit={2,-3} {3}" -f $(if ($s.ok) { 'PASS' } else { 'FAIL' }), $s.kind, $s.exit, $s.name))
    if ($s.summary) { [void]$text.AppendLine("        " + $s.summary) }
    foreach ($f in $s.fails) { [void]$text.AppendLine("        " + $f) }
}
[void]$text.AppendLine('')
[void]$text.AppendLine("$($script:steps.Count - $failedSteps)/$($script:steps.Count) steps passed")
$text = Sanitize ($text.ToString())
Write-Output $text
if ($Receipts) {
    New-Item -ItemType Directory -Force -Path $Receipts | Out-Null
    $leaf = if ($Red) { 'a-boundary-red.txt' } else { 'a-boundary-green.txt' }
    [IO.File]::WriteAllText((Join-Path $Receipts $leaf), $text)
    [IO.File]::WriteAllText((Join-Path $Receipts ($leaf -replace '\.txt$', '.full.log')), (Sanitize ($script:log.ToString())))
}
exit $(if ($failedSteps -eq 0) { 0 } else { 1 })
