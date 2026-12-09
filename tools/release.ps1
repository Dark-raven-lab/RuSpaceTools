# Builds RuSpaceTools, packs it the way Torch takes a plugin (RuSpaceTools.dll and manifest.xml at the root of the zip),
# copies the zip to the local test server and, with -Publish, tags the version and makes a GitHub release with the zip.
#
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1             build, pack, copy to the test server
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Publish    the same, then tag v<version> and release it
#
# The version is the one in manifest.xml: raise <Version> and commit it before publishing.
# Publishing needs the GitHub CLI (gh) logged in, a clean working tree and master pushed to origin.
param(
    [switch]$Publish,
    # the Torch server the plugin is built against (its Torch.dll and DedicatedServer64)
    [string]$TorchDir = 'C:\Server-SE\Torch',
    # where the zip goes for testing
    [string]$TestPlugins = 'C:\Server-SE\Torch\Plugins',
    # don't copy it there (for example while the test server is starting)
    [switch]$NoCopy
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$plugin = 'RuSpaceTools'

# git writes progress to stderr even when it succeeds; with "Stop" Windows PowerShell would take that for an error
function Invoke-Git {
    $ErrorActionPreference = 'Continue'
    $output = & git -C $repo @args 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed: $($output -join "`n")" }
    return $output
}

# --- version -----------------------------------------------------------------------------------------------------------
$manifestPath = Join-Path $repo 'manifest.xml'
$version = ([xml](Get-Content $manifestPath -Raw)).PluginManifest.Version
if ($version -notmatch '^v\d+\.\d+\.\d+$') { throw "manifest.xml: <Version> should look like v1.2.3, it is '$version'" }
Write-Host "$plugin $version"

# --- checks before publishing (nothing is built if they fail) ----------------------------------------------------------
if ($Publish) {
    $gh = (Get-Command gh -ErrorAction SilentlyContinue).Source
    if (-not $gh) { $gh = Join-Path $env:ProgramFiles 'GitHub CLI\gh.exe' }
    if (-not (Test-Path $gh)) { throw 'GitHub CLI (gh) not found: winget install --id GitHub.cli, then gh auth login' }

    if (Invoke-Git status --porcelain) { throw 'The working tree has uncommitted changes: commit them first' }
    if ((Invoke-Git rev-parse --abbrev-ref HEAD) -ne 'master') { throw 'Releases are made from master' }
    Invoke-Git fetch --quiet origin | Out-Null
    if ((Invoke-Git rev-parse HEAD) -ne (Invoke-Git rev-parse origin/master)) { throw 'master differs from origin/master: push or pull first' }
    if (Invoke-Git tag --list $version) { throw "Tag $version already exists: raise <Version> in manifest.xml" }
    if (Invoke-Git ls-remote --tags origin "refs/tags/$version") { throw "Tag $version already exists on GitHub" }
}

# --- build -------------------------------------------------------------------------------------------------------------
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild not found (Visual Studio 2022 with .NET desktop development)' }
foreach ($needed in "$TorchDir\Torch.dll", "$TorchDir\DedicatedServer64\Sandbox.Game.dll") {
    if (-not (Test-Path $needed)) { throw "Not found: $needed (TorchDir is '$TorchDir')" }
}

$project = Join-Path $repo "$plugin\$plugin.csproj"
foreach ($dir in 'bin', 'obj') {
    $path = Join-Path $repo "$plugin\$dir"
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}
& $msbuild $project /p:Configuration=Release "/p:TorchDir=$TorchDir" /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw "The build failed ($LASTEXITCODE)" }

# --- pack --------------------------------------------------------------------------------------------------------------
$stage = Join-Path $repo "Build\$plugin"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $repo "$plugin\bin\Release\$plugin.dll") $stage
Copy-Item $manifestPath $stage

$zip = Join-Path $repo "Build\$plugin.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
Remove-Item $stage -Recurse -Force
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host "Packed: $zip ($((Get-Item $zip).Length) bytes, SHA256 $hash)"

if (-not $NoCopy) {
    if (Test-Path $TestPlugins) {
        Copy-Item $zip (Join-Path $TestPlugins "$plugin.zip") -Force
        Write-Host "Copied to $TestPlugins (loads at the test server's next start)"
    }
    else {
        Write-Warning "Not copied: $TestPlugins does not exist"
    }
}

if (-not $Publish) { return }

# --- tag and release ---------------------------------------------------------------------------------------------------
# notes: the commits since the previous release, without merge commits
$previous = (Invoke-Git tag --list 'v*' --sort=-v:refname) | Select-Object -First 1
if ($previous) {
    $commits = Invoke-Git log "$previous..HEAD" --no-merges '--pretty=format:- %s'
    $notes = "Изменения с $previous`n`n" + ($commits -join "`n")
}
else {
    $notes = 'Первый релиз RuSpaceTools.'
}
$notes += "`n`nУстановка: положить $plugin.zip в папку Plugins сервера Torch и перезапустить сервер.`nSHA256: $hash"
$notesFile = Join-Path $env:TEMP "$plugin-$version-notes.md"
[IO.File]::WriteAllText($notesFile, $notes, (New-Object Text.UTF8Encoding $false))

Invoke-Git tag -a $version -m "$plugin $version" | Out-Null
try {
    Invoke-Git push origin $version | Out-Null
}
catch {
    Invoke-Git tag -d $version | Out-Null
    throw
}
& $gh release create $version $zip --repo 'Dark-raven-lab/RuSpaceTools' --title "$plugin $version" --notes-file $notesFile --verify-tag
if ($LASTEXITCODE -ne 0) { throw "gh release create failed ($LASTEXITCODE); the tag $version is already on GitHub" }
Remove-Item $notesFile -Force
Write-Host "Released $version"
