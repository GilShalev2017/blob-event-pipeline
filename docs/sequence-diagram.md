# Sequence diagrams

GitHub renders these Mermaid diagrams. Names match the deployed resources
(`gilfest3c7dab`, `gilfe-func-3c7dab`, `gilfe-kv-3c7dab`, `gilfe-ai-3c7dab`).

Zoomable SVG versions (open in a browser, Ctrl + mouse wheel to zoom):
[upload to end](images/sequence-upload-to-end.svg) · [deployment](images/sequence-deployment.svg)

## 1. A file from upload to the end

```mermaid
sequenceDiagram
    autonumber
    actor U as User / CLI
    participant B as Blob Storage<br/>container "uploads"
    participant EG as Event Grid<br/>system topic + subscription
    participant F1 as Function OnBlobCreated<br/>(Flex, managed identity)
    participant ID as Microsoft Entra ID<br/>(managed identity tokens)
    participant KV as Key Vault<br/>secret ExternalApiKey
    participant Q as Storage Queue<br/>"file-events"
    participant F2 as Function ProcessFileMessage<br/>(bonus consumer)
    participant PQ as Storage Queue<br/>"file-events-poison"
    participant DL as Blob container<br/>"eventgrid-deadletter"
    participant AI as Application Insights<br/>+ Log Analytics
    participant AL as Alert rule<br/>+ action group
    actor E as E-mail inbox

    U->>B: Upload blob (PutBlob / PutBlockList)
    B-->>EG: Microsoft.Storage.BlobCreated
    Note over EG: Filter: subject starts with /containers/uploads/<br/>and data.api is a completed write
    EG->>F1: Deliver event (AzureFunction endpoint)
    F1->>F1: Parse event: name, size, content type, eventTime
    F1->>F1: Validate rules (empty, too big, blocked type)

    alt File breaks a rule
        F1->>AI: customEvent FileRejected (reason)
        F1-->>EG: 200 OK (not retried, nothing queued)
    else File is acceptable
        F1->>ID: Get token for Key Vault (first call, then cached)
        ID-->>F1: Access token
        F1->>KV: GetSecret ExternalApiKey (cached 10 min)
        KV-->>F1: Secret value (in memory only)
        F1->>F1: HMAC-SHA256 sign the message
        F1->>Q: SendMessage JSON {fileName, sizeBytes, contentType, uploadedAt, ..., signature}
        F1->>AI: customEvent FileQueued
        F1-->>EG: 200 OK
    end

    opt Unexpected error in OnBlobCreated (Key Vault or queue unreachable)
        F1->>AI: customEvent FileFailed (Stage = Intake)
        F1-->>EG: Error
        loop Up to 10 attempts within 24 h, exponential back-off
            EG->>F1: Redeliver the same event
        end
        EG->>DL: Dead-letter the event (topic's managed identity)
    end

    Q-->>F2: Queue trigger dequeues the message
    F2->>KV: Read key (cached) and verify signature
    alt Signature invalid
        F2->>AI: customEvent FileFailed (not retried)
    else Processing succeeds
        F2->>B: Read blob (stream) with managed identity
        F2->>F2: SHA-256 + line count
        F2->>AI: customEvent FileProcessed
        F2-->>Q: Message deleted
    else Processing throws (e.g. "fail-" test file)
        loop dequeueCount 1..5 (host.json maxDequeueCount)
            Q-->>F2: Message visible again, retry
        end
        F2->>AI: customEvent FileFailed (Stage = Process) on attempt 5
        Q->>PQ: Runtime moves message to poison queue
    end

    loop Every 5 minutes
        AL->>AI: KQL: customEvents FileRejected or FileFailed in last 5 min
        alt Count greater than 0
            AL->>E: Alert e-mail (Azure Monitor)
        end
    end
```

## 2. Deployment (infrastructure and code)

```mermaid
sequenceDiagram
    autonumber
    actor D as Developer
    participant ARM as Azure Resource Manager
    participant FA as Function App (Flex)
    participant ST as Storage "function-deployments"
    participant GH as GitHub Actions
    participant ID as Microsoft Entra ID
    participant MI as Managed identity<br/>gilfe-github-deployer

    Note over D,ARM: scripts/deploy.ps1
    D->>ARM: what-if infra/main.bicep (dry run)
    D->>ARM: Stage 1 - deploy main.bicep (storage, queues, Key Vault + secret,<br/>Flex plan + app, roles, App Insights, alert, CI identity)
    D->>FA: Stage 2 - zip deploy (dotnet publish, .azurefunctions at zip root)
    FA->>ST: Package stored, functions indexed
    D->>ARM: Stage 3 - deploy eventgrid.bicep (system topic, subscription, dead-letter)

    Note over GH,MI: Every push to main
    GH->>GH: dotnet test + dotnet publish + zip
    GH->>ID: OIDC token from GitHub (subject repo:owner/repo:ref:refs/heads/main)
    ID->>MI: Match federated credential
    ID-->>GH: Azure access token (no secret stored in GitHub)
    GH->>FA: az functionapp deployment source config-zip
    GH->>FA: Smoke check: OnBlobCreated is listed
```
