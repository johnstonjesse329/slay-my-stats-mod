# Builds the mod and copies it into the game's mods folder, set up to upload every run to prod.
#
#   .\install.ps1                      look up the upload address from AWS
#
# With a mod loaded the game keeps its saves in a separate "modded" folder. To go back, delete
# <game>\mods\SlayMyStats.

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$url = aws cloudformation describe-stacks --stack-name SlayMyStatsStack --output text `
    --query "Stacks[0].Outputs[?OutputKey=='ModIngestFunctionUrl'].OutputValue"
if ($LASTEXITCODE -ne 0 -or "$url" -notlike "https://*") {
    throw "Couldn't read prod's ModIngestFunctionUrl from AWS. Sign in to AWS, or write SlayMyStats.config.json by hand."
}
$endpoints = [ordered]@{ prod = "$($url.Trim().TrimEnd('/'))/mod" }
Write-Host "Uploading to prod: $($endpoints.prod)"

[ordered]@{ enabled = $true; endpoints = $endpoints } | ConvertTo-Json | Set-Content SlayMyStats.config.json

dotnet build -p:InstallMod=true
if ($LASTEXITCODE -ne 0) { throw "Build failed; nothing was installed." }
