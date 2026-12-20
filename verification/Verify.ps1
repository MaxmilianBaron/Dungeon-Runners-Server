# Generate only the native integer kernel, keeping the server independent of the verifier runtime.
[CmdletBinding()]
param(
    [string] $Dafny = "dafny",
    [string] $TlcJar = $env:TLA2TOOLS_JAR,
    [switch] $Update
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$target = Join-Path $root 'DungeonRunnersServer/Source/Server/Gameplay/Combat/HealthWire.cs'
$work = Join-Path $root 'Temp/HealthVerification'
New-Item -ItemType Directory -Force -Path $work | Out-Null
$translation = Join-Path $work 'Verified.cs'
$version = & $Dafny --version
if ($LASTEXITCODE -or $version -notmatch '^4\.11\.0(\+|$)') { throw 'Use Dafny 4.11.0 for reproducible translation.' }
& $Dafny translate cs (Join-Path $PSScriptRoot 'HealthWire.dfy') -o $translation
if ($LASTEXITCODE) { throw 'Dafny verification or translation failed.' }

# The pinned translator also emits metadata and range enumerators referencing DafnyRuntime.
# Preserve the executable methods verbatim except for the module qualifier.
$translated = [IO.File]::ReadAllText($translation).Replace("`r`n", "`n")
$body = [regex]::Match($translated, '(?ms)^  public partial class HealthWire \{\n    public HealthWire\(\) \{\n    \}\n(?<body>.*?)^  \}$')
if (!$body.Success) { throw 'Unexpected Dafny class layout.' }
$methods = $body.Groups['body'].Value.Replace('VerifiedHealth.HealthWire.', 'HealthWire.')
if ($methods -match 'Dafny\.|BigInteger|VerifiedHealth\.' -or $methods -notmatch 'public static uint PacketHP\(') {
    throw 'Expected standalone, native integer operations.'
}
$code = "// Generated from verification/HealthWire.dfy by verification/Verify.ps1 -Update.`nnamespace DungeonRunners.Combat;`n`ninternal static class HealthWire`n{`n" + $methods + "}`n"
if ($Update) {
    [IO.File]::WriteAllText($target, $code, [Text.UTF8Encoding]::new($false))
} elseif ([IO.File]::ReadAllText($target).Replace("`r`n", "`n") -cne $code) {
    throw 'HealthWire.cs is out of sync. Review the proof and regenerate with -Update.'
}

if (!$TlcJar -or !(Test-Path -LiteralPath $TlcJar -PathType Leaf)) { throw 'Set TLA2TOOLS_JAR or pass -TlcJar.' }
$jar = (Resolve-Path -LiteralPath $TlcJar).Path
Push-Location $work
try {
    Copy-Item (Join-Path $PSScriptRoot 'HealthSync.tla'), (Join-Path $PSScriptRoot 'HealthSync.cfg') .
    & java -XX:+UseParallelGC -Xmx512m -cp $jar tlc2.TLC -workers 1 -cleanup -config HealthSync.cfg HealthSync
    if ($LASTEXITCODE) { throw 'TLC found a violation or failed to check the model.' }
} finally {
    Pop-Location
}
