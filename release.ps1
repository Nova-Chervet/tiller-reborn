<#
.SYNOPSIS
  Publishes a new version of Tiller Reborn.

.DESCRIPTION
  1. Checks the repository: on master/main, up to date with GitHub, tag not already used.
  2. Shows what goes into the release (commits since the last version, uncommitted files)
     and asks for confirmation. Nothing is changed before that.
  3. Sets <Version> in TillerApp\TillerApp.csproj, commits ("Version x.y.z"), creates the tag
     and pushes the branch and the tag.
  GitHub Actions (.github/workflows/build.yml) then builds Tiller-x.y.z-win-x64.exe and creates
  the GitHub release; the app's update check finds it from there.

.EXAMPLE
  .\release.ps1 1.3.0
.EXAMPLE
  .\release.ps1          # asks for the version, suggests the next minor one
#>
param([string]$Version)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Fail($message) {
    Write-Host ''
    Write-Host $message -ForegroundColor Red
    exit 1
}

# Runs git and stops on error (git does not throw by itself).
function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) { Fail "Failed: git $($args -join ' ')" }
}

function Confirm-Yes($question) {
    $answer = Read-Host "$question (y/N)"
    return $answer -match '^(y|yes|o|oui)$'
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Fail 'git is not installed or not in the PATH.' }

# ------------------------------------------------------------ checks

$branch = (git branch --show-current).Trim()
if ($branch -ne 'master' -and $branch -ne 'main') {
    Fail "You are on the branch '$branch'. Releases are made from master: git checkout master"
}

Write-Host 'Fetching from GitHub...'
Invoke-Git fetch --quiet --tags origin
$behind = [int](git rev-list --count "HEAD..origin/$branch")
if ($behind -gt 0) { Fail "GitHub has $behind commit(s) you do not have yet. Run 'git pull' first." }

# Last version, from the tags (1.2.0 or v1.2.0)
$versions = @(git tag --list |
    Where-Object { $_ -match '^[vV]?\d+\.\d+\.\d+$' } |
    ForEach-Object { [version]($_.TrimStart('v', 'V')) } |
    Sort-Object -Descending)
$last = if ($versions.Count -gt 0) { $versions[0] } else { [version]'0.0.0' }
$lastTag = git tag --list "$last", "v$last" | Select-Object -First 1

if (-not $Version) {
    $suggest = '{0}.{1}.0' -f $last.Major, ($last.Minor + 1)
    Write-Host "Last version: $last"
    $Version = Read-Host "New version [$suggest]"
    if (-not $Version) { $Version = $suggest }
}
$Version = $Version.Trim().TrimStart('v', 'V')
if ($Version -notmatch '^\d+\.\d+\.\d+$') { Fail "'$Version' is not a version like 1.3.0." }
if ([version]$Version -le $last) { Fail "$Version is not newer than the last version ($last)." }
if (git tag --list "$Version", "v$Version") { Fail "The tag $Version already exists." }

# ------------------------------------------------------------ summary

Write-Host ''
Write-Host "Release $Version (last: $last), branch $branch" -ForegroundColor Cyan
if ($lastTag) {
    $log = @(git log --oneline "$lastTag..HEAD")
    Write-Host "Commits since ${lastTag}: $($log.Count)"
    $log | Select-Object -First 30 | ForEach-Object { Write-Host "  $_" }
    if ($log.Count -gt 30) { Write-Host '  ...' }
}
$dirty = @(git status --porcelain)
if ($dirty.Count -gt 0) {
    Write-Host ''
    Write-Host 'Uncommitted changes, they will go into the release commit:' -ForegroundColor Yellow
    $dirty | ForEach-Object { Write-Host "  $_" }
}
# ------------------------------------------------------------ release notes
# Drafted from the commit messages, then opened in Notepad to be written properly. They become the
# tag message, and build.yml puts them on the GitHub release page.

$notesFile = Join-Path $env:TEMP "tiller-release-notes-$Version.md"
if (-not (Test-Path $notesFile)) {
    $draft = @("## What's new", '')
    if ($lastTag) {
        $draft += @(git log --no-merges --pretty=format:'- %s' "$lastTag..HEAD" | Where-Object { $_ -notmatch '^- Version \d' })
    }
    $draft += @('', '<!--', "  Release notes for $Version, in Markdown (shown on the GitHub release page).",
        '  The lines above come from the commit messages: rewrite them for the users.',
        '  Everything inside this comment is removed. Save, then close Notepad to continue.',
        '  An empty file publishes the release without notes.', '-->')
    [IO.File]::WriteAllLines($notesFile, $draft, (New-Object System.Text.UTF8Encoding($false)))
}
Write-Host ''
Write-Host 'Write the release notes in Notepad, save and close it to continue...'
Start-Process notepad.exe -ArgumentList "`"$notesFile`"" -Wait
$notes = [IO.File]::ReadAllText($notesFile)
$notes = ([regex]::Replace($notes, '(?s)<!--.*?-->', '')).Trim()

Write-Host ''
if ($notes) {
    Write-Host 'Release notes:' -ForegroundColor Cyan
    $notes -split "`r?`n" | ForEach-Object { Write-Host "  $_" }
} else {
    Write-Host 'No release notes.' -ForegroundColor Yellow
}
Write-Host ''
if (-not (Confirm-Yes "Publish version $Version on GitHub?")) {
    Fail "Cancelled: nothing was changed (your notes are kept for next time: $notesFile)."
}

# ------------------------------------------------------------ release

$csproj = Join-Path $PSScriptRoot 'TillerApp\TillerApp.csproj'
$text = [IO.File]::ReadAllText($csproj)
if ($text -notmatch '<Version>[^<]*</Version>') { Fail 'No <Version> in TillerApp.csproj.' }
$text = [regex]::Replace($text, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($csproj, $text, (New-Object System.Text.UTF8Encoding($false)))

Invoke-Git add -A
git diff --cached --quiet
if ($LASTEXITCODE -ne 0) { Invoke-Git commit --quiet -m "Version $Version" }
if (-not $notes) { $notes = "Tiller Reborn $Version" }
$tagMessage = Join-Path $env:TEMP "tiller-tag-message-$Version.txt"
[IO.File]::WriteAllText($tagMessage, $notes + "`n", (New-Object System.Text.UTF8Encoding($false)))
# verbatim: keep the Markdown as written (the default cleanup would drop lines starting with #)
Invoke-Git tag -a $Version --cleanup=verbatim -F $tagMessage
Remove-Item $tagMessage, $notesFile -ErrorAction SilentlyContinue
Write-Host 'Pushing...'
Invoke-Git push --quiet origin $branch
Invoke-Git push --quiet origin $Version

# Link to the build, from the remote address (https or ssh)
$repo = (git remote get-url origin) -replace '\.git$', '' -replace '^git@github\.com:', 'https://github.com/'
Write-Host ''
Write-Host "Version $Version pushed." -ForegroundColor Green
Write-Host "GitHub is building it (a few minutes): $repo/actions"
Write-Host "The release will be here: $repo/releases/tag/$Version"
