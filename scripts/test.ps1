# End-to-end check in Azure: uploads a few files that exercise every path, then shows the poison
# queue and the KQL summary. Uses the storage account key through the CLI (--auth-mode key), because
# a guest user cannot be given data-plane roles; the Function itself uses its managed identity.
#
#   powershell -ExecutionPolicy Bypass -File scripts\test.ps1
param(
    [string] $ResourceGroup = 'rg-interview-gil-20261220',
    [int] $WaitSeconds = 90
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$out = (az deployment group show -g $ResourceGroup -n main --query properties.outputs -o json) | ConvertFrom-Json
$storage = $out.storageAccountName.value
$insights = $out.appInsightsName.value
$stamp = Get-Date -Format 'HHmmss'
# Fetched once (never printed) so every az storage call doesn't look it up and warn again.
$key = az storage account keys list -n $storage -g $ResourceGroup --query '[0].value' -o tsv
$env:AZURE_STORAGE_ACCOUNT = $storage
$env:AZURE_STORAGE_KEY = $key

# Windows PowerShell 5.1 mangles double quotes in arguments to native programs (az), so send KQL as
# one line, comments removed, string literals in single quotes (KQL accepts both).
function Get-Kql([string] $file) {
    ((Get-Content $file) | ForEach-Object { ($_ -replace '//.*$', '').Trim() } | Where-Object { $_ }) -join ' ' -replace '"', "'"
}

$dir = Join-Path ([IO.Path]::GetTempPath()) "fileevents-test-$stamp"
New-Item -ItemType Directory -Path $dir | Out-Null
Set-Content "$dir\notes-$stamp.txt" "line one`nline two`nline three"          # -> Queued + Processed
Set-Content "$dir\sales-$stamp.csv" "id,amount`n1,10`n2,20"                     # -> Queued + Processed
New-Item -ItemType File "$dir\empty-$stamp.txt" | Out-Null                       # -> Rejected (empty)
Set-Content "$dir\tool-$stamp.exe" 'not really an exe'                          # -> Rejected (blocked type)
Set-Content "$dir\fail-demo-$stamp.txt" 'the consumer throws on purpose'        # -> Queued, 5 retries, poison, Failed

Write-Host "Uploading 5 files to $storage/uploads ..." -ForegroundColor Cyan
Get-ChildItem $dir | ForEach-Object {
    az storage blob upload -c uploads -f $_.FullName -n "test/$($_.Name)" --overwrite -o none --only-show-errors
    Write-Host "  uploaded test/$($_.Name)"
}

Write-Host "Waiting $WaitSeconds s for Event Grid, the functions and the retries..." -ForegroundColor Cyan
Start-Sleep -Seconds $WaitSeconds

Write-Host "`nPoison queue (expect the fail-demo message):" -ForegroundColor Cyan
az storage message peek -q file-events-poison --num-messages 10 --query '[].content' -o tsv --only-show-errors

Write-Host "`nfile-events queue (empty when the bonus consumer is running; see README to pause it):" -ForegroundColor Cyan
az storage message peek -q file-events --num-messages 10 --query '[].content' -o tsv --only-show-errors

Write-Host "`nApp Insights summary (telemetry can lag 2-5 minutes; re-run the query if it is still empty):" -ForegroundColor Cyan
az config set extension.use_dynamic_install=yes_without_prompt -o none 2>$null
az monitor app-insights query --apps $insights -g $ResourceGroup --analytics-query (Get-Kql "$root\queries\files-summary.kql") --query 'tables[0]' -o json
Write-Host "`nFailed files:" -ForegroundColor Cyan
az monitor app-insights query --apps $insights -g $ResourceGroup --analytics-query (Get-Kql "$root\queries\failed-files.kql") --query 'tables[0].rows' -o table

Remove-Item $dir -Recurse -Force
Remove-Item Env:AZURE_STORAGE_KEY, Env:AZURE_STORAGE_ACCOUNT -ErrorAction SilentlyContinue
Write-Host "`nExpected: Queued 3 (notes, sales, fail-demo), Processed 2, Rejected 2 (empty, exe), Failed 1 (fail-demo -> poison) + an alert e-mail within ~10 min."
