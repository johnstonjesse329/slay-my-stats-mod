# Fills workshop\content with what a Workshop upload ships, and fetches Mega Crit's uploader. Uploads nothing.
#
#   .\workshop\stage.ps1 -Uploads On     subscribers upload to prod as soon as the mod loads
#   .\workshop\stage.ps1 -Uploads Off    subscribers turn uploads on themselves (see the Workshop description)
#   .\workshop\stage.ps1 -Uploads On -PicksFile <picks.json.gz>    bundle this pick model, not prod's
#
# The .dll carries the day's stats snapshot and pick model (bundle\, downloaded from prod).
# content\ gets the release .dll, the manifest and a SlayMyStats.config.json pointing at prod only (gamma stays
# yours, through install.ps1). A player's own %APPDATA%\SlayTheSpire2\steam\<your Steam ID>\mod_data\slaymystats-9acc95b6b7835a12\data\config.json overrides it, and
# survives updates; this one doesn't, since Steam replaces the mod's folder each time.
#
# Then, with Steam running and signed in to the account that owns the Workshop item:
#
#   .\workshop\.uploader\ModUploader.exe upload -w workshop
#
# The first upload creates the item and writes workshop\mod_id.txt (commit it); later ones update that item.
# Visibility, branches and the change note come from workshop.json on every upload.

param(
    [Parameter(Mandatory)][ValidateSet("On", "Off")][string]$Uploads,
    # A pick model file to bundle in place of prod's (mod/v1/picks.json.gz), for a release that must carry the
    # exact model it was tested with, or while prod publishes none.
    [string]$PicksFile
)

$ErrorActionPreference = "Stop"
$workshop = $PSScriptRoot
$repo = Split-Path $workshop

# The first Python that runs: on Windows "python3" can be the Microsoft Store alias, which only prints a hint.
$py = Get-Command python3, python -CommandType Application -ErrorAction SilentlyContinue | Where-Object {
    try { (& $_.Source -c "print('ok')" 2>$null) -eq "ok" } catch { $false }
} | Select-Object -First 1

# A release needs a recorded pass of the limit check on this code (tools/perf_stamp.py). Test builds staged
# with uploads off (tools/install_local.py) don't.
$version = (Get-Content "$repo\SlayMyStats.json" -Raw | ConvertFrom-Json).version
if ($Uploads -eq "On" -or $version -notmatch '-test\.\d+$') {
    if (-not $py) { throw "No working python found; can't check the limit check's record, so nothing was staged." }
    Push-Location $repo
    try { & $py.Source "$repo\tools\perf_stamp.py" require | Out-Host; $gate = $LASTEXITCODE }
    finally { Pop-Location }
    # 3 is a refusal (tools/perf_stamp.py). Anything else but 0 means the check never ran: leave content\ alone.
    if ($gate -ne 0 -and $gate -ne 3) { throw "The limit check's record couldn't be read (exit $gate); nothing was staged." }
    if ($gate -eq 3) {
        # Nothing staged earlier is left to upload by mistake.
        $old = Join-Path $workshop "content"
        if (Test-Path $old) { Remove-Item $old -Recurse -Force }
        throw "The limit check has not passed for this code; nothing was staged."
    }
}

# Mega Crit's uploader, pinned: https://github.com/megacrit/sts2-mod-uploader
$uploaderVersion = "v0.2.0"
$uploaderSha256 = "2B55C19CC5932235CA9DBD663CA07D04E5D5A0018402303199F9B4EC8CA06578"
$uploaderDir = Join-Path $workshop ".uploader"
if (-not (Test-Path (Join-Path $uploaderDir "ModUploader.exe"))) {
    $zip = Join-Path ([IO.Path]::GetTempPath()) "ModUploader-$uploaderVersion-win-x64.zip"
    Invoke-WebRequest "https://github.com/megacrit/sts2-mod-uploader/releases/download/$uploaderVersion/ModUploader-win-x64.zip" -OutFile $zip
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $uploaderSha256) {
        Remove-Item $zip
        throw "The uploader download doesn't match the pinned hash; not using it."
    }
    Expand-Archive $zip $uploaderDir -Force
    Remove-Item $zip
}

$url = aws cloudformation describe-stacks --stack-name SlayMyStatsStack --output text `
    --query "Stacks[0].Outputs[?OutputKey=='ModIngestFunctionUrl'].OutputValue"
if ($LASTEXITCODE -ne 0 -or "$url" -notlike "https://*") {
    throw "Couldn't read prod's ModIngestFunctionUrl from AWS. Sign in to AWS and run this again."
}

# The stats snapshot built into the .dll, so a fresh install has numbers before its first download. The site
# serves both files gzipped; they are bundled that way.
$statsUrl = "https://slay-my-stats.com/mod/v1/pack.json.gz"
$bundle = Join-Path $workshop "bundle"
if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
New-Item -ItemType Directory $bundle | Out-Null
$http = [Net.Http.HttpClient]::new()
$pack = $http.GetByteArrayAsync($statsUrl).GetAwaiter().GetResult()
[IO.File]::WriteAllBytes((Join-Path $bundle "pack.json.gz"), $pack)
$json = [IO.StreamReader]::new([IO.Compression.GZipStream]::new([IO.MemoryStream]::new($pack),
    [IO.Compression.CompressionMode]::Decompress)).ReadToEnd() | ConvertFrom-Json
if ($json.v -ne 1) { throw "The stats snapshot isn't one this mod reads." }
if ($json.synergy) {
    $synergy = $http.GetByteArrayAsync([Uri]::new([Uri]$statsUrl, [string]$json.synergy)).GetAwaiter().GetResult()
    [IO.File]::WriteAllBytes((Join-Path $bundle "synergy.json"), $synergy)
}
# The pick model beside it (picks.json.gz); a release is staged only with one this mod reads.
$picks = if ($PicksFile) { [IO.File]::ReadAllBytes((Resolve-Path $PicksFile)) }
    else { $http.GetByteArrayAsync([Uri]::new([Uri]$statsUrl, "picks.json.gz")).GetAwaiter().GetResult() }
$picksJson = [IO.StreamReader]::new([IO.Compression.GZipStream]::new([IO.MemoryStream]::new($picks),
    [IO.Compression.CompressionMode]::Decompress)).ReadToEnd() | ConvertFrom-Json
if ($picksJson.v -ne 1) { throw "The pick model isn't one this mod reads." }
[IO.File]::WriteAllBytes((Join-Path $bundle "picks.json.gz"), $picks)

dotnet build "$repo\SlayMyStats.csproj" -c ExportRelease
if ($LASTEXITCODE -ne 0) { throw "Build failed; nothing was staged." }
$dll = (dotnet msbuild "$repo\SlayMyStats.csproj" -p:Configuration=ExportRelease -getProperty:TargetPath).Trim()

$content = Join-Path $workshop "content"
if (Test-Path $content) { Remove-Item $content -Recurse -Force }
New-Item -ItemType Directory $content | Out-Null
Copy-Item $dll, "$repo\SlayMyStats.json", "$repo\THIRD_PARTY_NOTICES.md" $content

if (-not $py) { Remove-Item $content -Recurse -Force; throw "No python found; can't run the Workshop rules check, so nothing was staged." }
# The bot network's data (six characters' graph.json + weights.bin + tokenizer files, the vocabulary), read by the mod
# through its own folder. botnet_stage.py checks every file's size and sha256 against the manifest before and after the copy.
& $py.Source "$repo\tools\botnet_stage.py" --dest (Join-Path $content "botnet")
if ($LASTEXITCODE -ne 0) { Remove-Item $content -Recurse -Force; throw "Staging the bot network data failed; nothing was staged." }

# Mega Crit's Workshop rules 1-4 on everything about to ship: native or non-.NET dlls, P/Invoke, runtime code
# generation, unlisted dlls (tools/package_scan.py). Also the source. A hit stops here, nothing is left staged.
& $py.Source "$repo\tools\check_mod_rules.py" --package $content --manifest "$repo\SlayMyStats.json"
$packageOk = $LASTEXITCODE -eq 0
$source = & $py.Source "$repo\tools\check_mod_rules.py"
$source | Out-Host
$sourceHits = $source -match "^NEW VIOLATION"
if (-not $packageOk -or $sourceHits) { Remove-Item $content -Recurse -Force; throw "The Workshop rules check failed (rules 1-4); nothing was staged." }
[ordered]@{ enabled = ($Uploads -eq "On"); statsUrl = $statsUrl; endpoints = [ordered]@{ prod = "$($url.Trim().TrimEnd('/'))/mod" } } |
    ConvertTo-Json | Set-Content (Join-Path $content "SlayMyStats.config.json")

Write-Host "Staged $version with uploads $($Uploads.ToLower()) by default:"
Get-ChildItem $content | ForEach-Object { Write-Host "  $($_.Name)  $($_.Length) bytes" }
Write-Host "Upload with: .\workshop\.uploader\ModUploader.exe upload -w workshop"
