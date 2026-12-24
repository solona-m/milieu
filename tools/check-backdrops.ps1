# Fails a plugin release whose bundled scenes aren't published (docs/adr/0007-plugin-releases-and-listing.md): the
# backdrops-v<N> release that Milieu/Assets/BackdropPins.cs pins must exist and hold every pinned scene at its size and
# SHA-256. One GitHub API request, nothing is downloaded. Runs under Windows PowerShell 5.1 and pwsh. Every failure
# writes one line naming the check, then exits 1. BackdropsPublishedScriptTests runs this against a loopback server.
#
#   & ./tools/check-backdrops.ps1        (GITHUB_TOKEN is optional: it only avoids the anonymous rate limit)
#
# No [Parameter()] or [CmdletBinding()] here: with either, 5.1's -File leaves $PSScriptRoot empty in a default.
param(
    [string]$Pins = "$PSScriptRoot/../Milieu/Assets/BackdropPins.cs",
    [string]$ApiBase = 'https://api.github.com/repos/solona-m/milieu/releases/tags/'
)

function Fail([string]$check, [string]$message) {
    [Console]::Error.WriteLine("check-backdrops: $check - " + ($message -replace '\s*[\r\n]+\s*', ' '))
    exit 1
}

# 1. The pins, as text: this runs before .NET is set up. A line it can't read fails rather than being skipped.
if (-not (Test-Path -LiteralPath $Pins -PathType Leaf)) { Fail 'pins' "$Pins does not exist" }
$lines = @(Get-Content -LiteralPath $Pins)
$tags = @($lines | Where-Object { $_ -cmatch '\bconst string Tag\b' })
if ($tags.Count -ne 1 -or $tags[0] -cnotmatch '^\s*public const string Tag = "(backdrops-v[0-9]+)";\s*$') {
    Fail 'pins' "no single readable Tag line in $Pins"
}
$tag = $Matches[1]
$scenes = @()
foreach ($line in $lines) {
    if ($line -cnotmatch '^\s*new\b') { continue }
    if ($line -cnotmatch '^\s*new\("([a-z0-9]+)", "[^"]+", ([0-9]+)L, "([0-9a-f]{64})"\),\s*$') {
        Fail 'pins' "can't read this pin: $($line.Trim())"
    }
    $scenes += [pscustomobject]@{ File = $Matches[1] + '.atex'; Bytes = $Matches[2]; Sha256 = $Matches[3] }
}
if ($scenes.Count -eq 0) { Fail 'pins' "no pinned scenes in $Pins" }

# 2. What GitHub holds for that tag.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$headers = @{ Accept = 'application/vnd.github+json' }
if ($env:GITHUB_TOKEN) { $headers.Authorization = "Bearer $env:GITHUB_TOKEN" }
$release = $null
try { $release = Invoke-RestMethod -Uri ($ApiBase + $tag) -Headers $headers -UseBasicParsing -TimeoutSec 60 }
catch { Fail 'release' "can't read the release ${tag}: $($_.Exception.Message) If it isn't published, publish it with tools/publish-backdrops.ps1; then re-run this job." }
if ("$($release.draft)" -ne 'False') { Fail 'release' "$tag is a draft, or the answer isn't a release" }

# 3. Positive proof: a scene counts only when everything about it matches, because under 5.1 an if whose condition
# throws is skipped and the script carries on. Sizes compare as text, so an odd value can't throw.
$verified = 0
$bad = @()
foreach ($scene in $scenes) {
    $asset = @($release.assets | Where-Object { $_.name -ceq $scene.File })
    if ($asset.Count -eq 1 -and "$($asset[0].state)" -ceq 'uploaded' -and "$($asset[0].size)" -ceq $scene.Bytes -and
        "$($asset[0].digest)" -ceq "sha256:$($scene.Sha256)") {
        $verified++
    } else {
        $bad += $scene.File
    }
}
if ($verified -gt 0 -and $verified -eq $scenes.Count) {
    Write-Host "check-backdrops: OK - $tag, $verified scenes"
    exit 0
}
Fail 'assets' "$tag does not hold these scenes as pinned (missing, not uploaded, or another size or SHA-256): $($bad -join ', ')"
