# Licence guard for publishing bundled backdrops (docs/adr/0005, amendment 2026-12-12). Reads
# Milieu/DefaultBackdrops/CREDITS.md as committed at a git revision (never the working tree) and fails closed: a git
# error (unknown revision, missing file), an empty file, or a licence placeholder (an opening square bracket followed
# by TODO) each exit 1 with one line naming the check. Runs under Windows PowerShell 5.1 and pwsh.
# CreditsCheckScriptTests runs it against temporary repositories; tools/publish-backdrops.ps1 calls it with the tag.
#
#   & ./tools/check-credits.ps1 -Rev backdrops-v4
param(
    [Parameter(Mandatory = $true)][string]$Rev,
    [string]$Repo = '.'
)

$ErrorActionPreference = 'Continue'
$PSNativeCommandUseErrorActionPreference = $false

function Fail([string]$check, [string]$message) {
    [Console]::Error.WriteLine("check-credits: $check - $message")
    exit 1
}

$path = 'Milieu/DefaultBackdrops/CREDITS.md'
$lines = & git -C $Repo show "${Rev}:$path" 2>$null
if ($LASTEXITCODE -ne 0) { Fail 'git' "cannot read $path at $Rev" }
$text = ($lines | Out-String)
if ([string]::IsNullOrWhiteSpace($text)) { Fail 'empty' "$path at $Rev is empty" }
if ($text.IndexOf('[TODO', [StringComparison]::OrdinalIgnoreCase) -ge 0) {
    Fail 'placeholder' "$path at $Rev still has a licence placeholder; confirm the licence and replace it before publishing"
}
exit 0
