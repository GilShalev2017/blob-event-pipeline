# Deploys the whole pipeline to the interview resource group, in the order Azure requires:
#   1. infra/main.bicep      storage, queue, Key Vault + secret, Flex Function + identity, App Insights, alert, CI/CD identity
#   2. function code         dotnet publish + zip deploy
#   3. infra/eventgrid.bicep system topic + subscription (the target function must exist first)
#
# Needs: az (logged in: az login --tenant <tenant-id>), .NET 10 SDK. Optional: gh (to set the CI/CD variables).
#
#   powershell -ExecutionPolicy Bypass -File scripts\deploy.ps1 -AlertEmail you@example.com -GitHubRepo owner/repo
#
# Safe to re-run. The external API key is generated on the first run only (or with -RotateApiKey);
# it is passed straight to ARM and never printed, written to disk or committed.
param(
    [Parameter(Mandatory)] [string] $AlertEmail,
    [string] $GitHubRepo = '',
    [string] $ResourceGroup = 'rg-interview-gil-20261220',
    [string] $NamePrefix = 'gilfe',
    [switch] $SkipWhatIf,
    [switch] $RotateApiKey,
    [ValidateSet('all', 'infra', 'code', 'eventgrid')] [string] $Stage = 'all'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$location = 'northeurope'

# Accept "owner/repo" or a full GitHub URL.
$GitHubRepo = ($GitHubRepo -replace '^https?://github\.com/', '' -replace '\.git$', '').Trim('/')

function Invoke-Checked {
    $exe, $rest = $args
    $output = & $exe @rest
    # Only the first two words of the command: arguments may reference secret parameter files.
    if ($LASTEXITCODE -ne 0) { throw "$exe $($rest[0..1] -join ' ') failed with exit code $LASTEXITCODE (see the error above)" }
    return $output
}

function Get-Outputs {
    (Invoke-Checked az deployment group show -g $ResourceGroup -n main --query properties.outputs -o json) | ConvertFrom-Json
}

# ---- 0. Checks ---------------------------------------------------------------------------------
$account = Invoke-Checked az account show -o json | ConvertFrom-Json
Write-Host "Subscription: $($account.name)  Tenant: $($account.tenantId)  RG: $ResourceGroup" -ForegroundColor Cyan
Invoke-Checked az group show -n $ResourceGroup -o none   # we never create the RG (no rights)

# Registering providers needs subscription rights we don't have: only check, and say who to ask.
foreach ($ns in 'Microsoft.Web', 'Microsoft.Storage', 'Microsoft.KeyVault', 'Microsoft.EventGrid', 'Microsoft.Insights', 'Microsoft.OperationalInsights', 'Microsoft.ManagedIdentity') {
    $state = az provider show -n $ns --query registrationState -o tsv 2>$null
    if ($state -ne 'Registered') { Write-Warning "$ns is '$state' - ask the interviewer to register it if a step fails." }
}

# ---- 1. Infrastructure -------------------------------------------------------------------------
if ($Stage -in 'all', 'infra') {
    # Generate the API key only when the secret does not exist yet (or when rotating).
    $apiKey = ''
    $vaultId = az resource list -g $ResourceGroup --resource-type Microsoft.KeyVault/vaults --query "[?starts_with(name, '$NamePrefix-kv-')].id | [0]" -o tsv 2>$null
    $secretExists = $false
    if ($vaultId) {
        az resource show --ids "$vaultId/secrets/ExternalApiKey" -o none 2>$null
        $secretExists = ($LASTEXITCODE -eq 0)
    }
    if (-not $secretExists -or $RotateApiKey) {
        $bytes = New-Object byte[] 32
        [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
        $apiKey = [Convert]::ToBase64String($bytes)
        Write-Host 'A new external API key will be stored in Key Vault (value not shown).'
    }

    # Non-secret parameters go in a temp file (easy JSON arrays); the key goes on the command line only.
    $extraSubjects = @()
    if ($GitHubRepo -and (Get-Command gh -ErrorAction SilentlyContinue)) {
        try {
            $owner, $name = $GitHubRepo.Split('/')
            $ownerId = gh api "repos/$GitHubRepo" --jq '.owner.id'
            $repoId = gh api "repos/$GitHubRepo" --jq '.id'
            if ($ownerId -and $repoId) { $extraSubjects = @("repo:$owner@$ownerId/$name@${repoId}:ref:refs/heads/main") }
        } catch { Write-Warning "Could not read repo ids with gh: $_" }
    }
    $paramFile = New-TemporaryFile
    @{
        '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters     = @{
            location            = @{ value = $location }
            namePrefix          = @{ value = $NamePrefix }
            alertEmail          = @{ value = $AlertEmail }
            githubRepo          = @{ value = $GitHubRepo }
            githubExtraSubjects = @{ value = $extraSubjects }
        }
    } | ConvertTo-Json -Depth 5 | Set-Content -Path $paramFile -Encoding ascii

    # The secret goes in its own short-lived parameter file (only readable by you, deleted in finally),
    # so it never appears on a command line, in an error message or in the console.
    $secretFile = New-TemporaryFile
    @{
        '$schema'      = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'
        contentVersion = '1.0.0.0'
        parameters     = @{ externalApiKey = @{ value = $apiKey } }
    } | ConvertTo-Json -Depth 5 | Set-Content -Path $secretFile -Encoding ascii
    $apiKey = $null

    try {
        if (-not $SkipWhatIf) {
            Write-Host '1a. What-if (shows policy / quota / permission problems before creating anything)' -ForegroundColor Cyan
            Invoke-Checked az deployment group what-if -g $ResourceGroup -n main -f "$root\infra\main.bicep" `
                -p "@$paramFile" -p "@$secretFile" --result-format ResourceIdOnly
        }
        Write-Host '1b. Deploying infra/main.bicep (a few minutes)' -ForegroundColor Cyan
        Invoke-Checked az deployment group create -g $ResourceGroup -n main -f "$root\infra\main.bicep" `
            -p "@$paramFile" -p "@$secretFile" -o none
    }
    finally {
        Remove-Item $paramFile, $secretFile -ErrorAction SilentlyContinue
    }
}

$out = Get-Outputs
$funcName = $out.functionAppName.value
$storageName = $out.storageAccountName.value

# ---- 2. Function code --------------------------------------------------------------------------
if ($Stage -in 'all', 'code') {
    Write-Host "2. Publishing the function code to $funcName" -ForegroundColor Cyan
    $publish = Join-Path ([IO.Path]::GetTempPath()) 'fileevents-publish'
    Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-Checked dotnet publish "$root\src\FileEvents.Functions" -c Release -o "$publish\app"
    # Flex requires the .azurefunctions folder at the zip root. Compress-Archive skips hidden items and
    # Windows PowerShell's ZipFile writes '\' separators (Linux then sees no folder), so build the zip by
    # hand: every file (-Force = hidden too), entry names with '/'.
    $src = (Resolve-Path "$publish\app").Path
    if (-not (Test-Path (Join-Path $src '.azurefunctions'))) { throw "Publish output has no .azurefunctions folder: $src" }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipPath = "$publish\function.zip"
    Remove-Item $zipPath -ErrorAction SilentlyContinue
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        Get-ChildItem -Path $src -Recurse -File -Force | ForEach-Object {
            $entry = $_.FullName.Substring($src.Length).TrimStart('\', '/').Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $entry) | Out-Null
        }
    }
    finally { $zip.Dispose() }
    Invoke-Checked az functionapp deployment source config-zip -g $ResourceGroup -n $funcName --src "$publish\function.zip" -o none

    Write-Host '   Waiting for the functions to be indexed...'
    $found = $false
    foreach ($i in 1..30) {
        $names = az functionapp function list -g $ResourceGroup -n $funcName --query '[].name' -o tsv 2>$null
        if ($names -match 'OnBlobCreated') { $found = $true; break }
        Start-Sleep -Seconds 10
    }
    if (-not $found) { throw 'OnBlobCreated did not appear. Check the Function App in the portal (Log stream), then re-run with -Stage code.' }
    Write-Host "   Functions: $($names -join ', ')"
}

# ---- 3. Event Grid -----------------------------------------------------------------------------
if ($Stage -in 'all', 'eventgrid') {
    Write-Host '3. Deploying infra/eventgrid.bicep' -ForegroundColor Cyan
    # The dead-letter role assignment can take a minute to propagate: retry once.
    foreach ($attempt in 1..2) {
        az deployment group create -g $ResourceGroup -n eventgrid -f "$root\infra\eventgrid.bicep" `
            -p storageAccountName=$storageName functionAppName=$funcName -o none
        if ($LASTEXITCODE -eq 0) { break }
        if ($attempt -eq 2) { throw 'Event Grid deployment failed twice; see the error above.' }
        Write-Warning 'Retrying in 60 s (role assignment propagation)...'
        Start-Sleep -Seconds 60
    }
}

# ---- CI/CD variables ---------------------------------------------------------------------------
if ($GitHubRepo) {
    $vars = [ordered]@{
        AZURE_CLIENT_ID        = $out.deployerClientId.value
        AZURE_TENANT_ID        = $out.tenantId.value
        AZURE_SUBSCRIPTION_ID  = $out.subscriptionId.value
        AZURE_RESOURCE_GROUP   = $ResourceGroup
        AZURE_FUNCTIONAPP_NAME = $funcName
    }
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        foreach ($k in $vars.Keys) { Invoke-Checked gh variable set $k --body $vars[$k] --repo $GitHubRepo }
        Write-Host "GitHub variables set on $GitHubRepo (they are ids, not secrets)." -ForegroundColor Green
    } else {
        Write-Host 'Add these as GitHub *variables* (Settings > Secrets and variables > Actions > Variables):'
        $vars.GetEnumerator() | ForEach-Object { Write-Host "  $($_.Key) = $($_.Value)" }
    }
}

Write-Host ''
Write-Host "Done. Function: $funcName   Storage: $storageName   App Insights: $($out.appInsightsName.value)" -ForegroundColor Green
Write-Host "Test it:  powershell -ExecutionPolicy Bypass -File scripts\test.ps1"
