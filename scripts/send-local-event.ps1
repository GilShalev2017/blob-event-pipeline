# Local test without Azure: Event Grid cannot reach your laptop, so we POST a BlobCreated event to the
# local Functions host the same way Event Grid would.
#   1. docker compose up -d        2. copy local.settings.example.json -> local.settings.json
#   3. cd src\FileEvents.Functions; func start        4. run this script
param([string] $FileName = 'hello.txt')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

# Put a real blob in Azurite so the bonus consumer can read it.
$tmp = New-TemporaryFile
Set-Content $tmp "hello`nfrom`nlocal"
az storage container create -n uploads --connection-string 'UseDevelopmentStorage=true' -o none
az storage blob upload -c uploads -f $tmp -n $FileName --connection-string 'UseDevelopmentStorage=true' --overwrite -o none
$size = (Get-Item $tmp).Length
Remove-Item $tmp

$event = Get-Content "$root\samples\blob-created-event.json" -Raw | ConvertFrom-Json
$event.id = [guid]::NewGuid().ToString()
$event.subject = "/blobServices/default/containers/uploads/blobs/$FileName"
$event.eventTime = (Get-Date).ToUniversalTime().ToString('o')
$event.data.contentType = 'text/plain'
$event.data.contentLength = $size
$event.data.url = "http://127.0.0.1:10000/devstoreaccount1/uploads/$FileName"

$body = ConvertTo-Json @($event) -Depth 10
Invoke-RestMethod -Method Post -Uri 'http://localhost:7071/runtime/webhooks/EventGrid?functionName=OnBlobCreated' `
    -Headers @{ 'aeg-event-type' = 'Notification' } -ContentType 'application/json' -Body $body
Write-Host "Sent BlobCreated for $FileName. Watch the 'func start' window; peek the queue with:"
Write-Host "  az storage message peek -q file-events --connection-string UseDevelopmentStorage=true"
