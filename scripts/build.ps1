param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../dist')
)

$ErrorActionPreference = 'Stop'
$OutputDirectory = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
function Resolve-Gac([string]$name) {
  $hit = Get-ChildItem "C:\Windows\Microsoft.NET\assembly\GAC_MSIL\$name" -Recurse -Filter "$name.dll" | Select-Object -First 1
  if (-not $hit) { throw "GAC lookup failed: $name" }
  $hit.FullName
}
$common = @('/nologo', '/warnaserror+', '/nowarn:0649', '/codepage:65001')
$ui = @('/r:System.Web.Extensions.dll', '/r:System.Core.dll')
$winforms = @('/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', '/r:System.Core.dll')
$hostSources = @('pip-host.cs','pip-ipc.cs','input-gate.cs','pip-drag.cs','pip-pointer.cs','pip-natural.cs','natural-input.cs','human-dispatch.cs','pip-human-host.cs','human-guard.cs','human-keyboard.cs','paced-typing.cs','grapheme-data.cs','session-identity.cs','mode-contract.cs')

Push-Location (Join-Path $PSScriptRoot '../omo-pip')
try {
    & $csc @common @ui ("/out:" + (Join-Path $OutputDirectory "omo-pip-mcp3.exe")) pip-mcp.cs mode-contract.cs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $csc @common /target:winexe @winforms ("/out:" + (Join-Path $OutputDirectory "omo-pip-keep.exe")) @hostSources
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $uiaRef1 = '/r:' + (Resolve-Gac 'UIAutomationClient')
    $uiaRef2 = '/r:' + (Resolve-Gac 'UIAutomationTypes')
    $uiaRef3 = '/r:' + (Resolve-Gac 'WindowsBase')
    Write-Host "uia refs: $uiaRef1 | $uiaRef2 | $uiaRef3"
    # /target:winexe: the helper runs on the child session's interactive
    # desktop for the whole session. As a console program Windows opens a
    # terminal window there that agents mistake for part of the sandbox;
    # its Main never uses Console (named pipe + file log), so GUI
    # subsystem = no window at all.
    & $csc @common /target:winexe /main:PipUia '/r:System.dll' @winforms $uiaRef1 $uiaRef2 $uiaRef3 ("/out:" + (Join-Path $OutputDirectory "omo-pip-uia.exe")) pip-uia.cs session-identity.cs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # One-time enabler: grants the Windows child-session consent the host
    # needs before Connect works. Run once, as admin, from the host's
    # Enable button.
    & $csc @common '/main:EnableChild' ("/out:" + (Join-Path $OutputDirectory "omo-pip-enable.exe")) enable-child.cs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # Session startup silencer: the host launches it at startup; it
    # pre-seeds the volatile explorer markers that keep autostart apps
    # out of fresh child sessions. /target:winexe: the host launches it
    # on the user's real desktop, where a console program would flash a
    # terminal window; its Main only logs to a file and returns an exit code.
    & $csc @common /target:winexe ("/out:" + (Join-Path $OutputDirectory "omo-pip-marker.exe")) pip-marker.cs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # Smoke: the bridge must list the 15 tools, including the newest ones.
    $listed = ('{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | & (Join-Path $OutputDirectory "omo-pip-mcp3.exe")) -join "`n"
    foreach ($tool in @('cua_wait_for','cua_element_at','cua_click','cua_up')) {
      if ($listed -notmatch [regex]::Escape($tool)) { throw "tools/list smoke failed: $tool missing" }
    }
    $tools = ($listed | ConvertFrom-Json).result.tools
    if ($tools.Count -ne 15) { throw "tools/list smoke failed: expected 15 tools, got $($tools.Count)" }
    Write-Host "tools/list smoke passed (15 tools)"

    # Gate: the windowless artifacts must be GUI subsystem
    # (IMAGE_SUBSYSTEM_WINDOWS_GUI = 2), never CUI (3), or they open a
    # console window on the child desktop (uia) / the user's desktop (marker).
    # PE layout: e_lfanew (Int32 LE) at 0x3C; Subsystem (UInt16 LE) at
    # e_lfanew + 24 + 68 for both PE32 and PE32+.
    foreach ($artifact in @('omo-pip-uia.exe', 'omo-pip-marker.exe')) {
        $artifactPath = Join-Path $OutputDirectory $artifact
        $peBytes = [System.IO.File]::ReadAllBytes($artifactPath)
        $peOffset = [BitConverter]::ToInt32($peBytes, 0x3C)
        $subsystem = [BitConverter]::ToUInt16($peBytes, $peOffset + 24 + 68)
        if ($subsystem -ne 2) {
            throw "PE subsystem gate failed: $artifactPath has Subsystem $subsystem, expected 2 (IMAGE_SUBSYSTEM_WINDOWS_GUI). Was /target:winexe dropped from the $artifact csc line?"
        }
        Write-Host "$artifact subsystem gate passed (2 = WINDOWS_GUI)"
    }
} finally {
    Pop-Location
}
