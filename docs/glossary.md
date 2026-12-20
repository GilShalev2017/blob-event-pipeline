# Glossary

## Azure services used

| Service | What it is | Its role in this solution |
|---|---|---|
| **Storage account** (Standard_LRS) | Azure's general storage resource; LRS = 3 copies in one datacenter | Holds the `uploads` container, the queues, the Function's deployment package and Event Grid dead letters |
| **Blob Storage / container** | Object storage for files ("blobs") grouped in containers | `uploads` is where files land; uploading one starts the pipeline |
| **Storage Queue** | Simple, cheap message queue inside a storage account (messages up to 64 KB, at-least-once) | `file-events` receives one JSON message per accepted file |
| **Poison queue** | Queue that receives messages that failed too many times (`<queue>-poison`, created by the Functions runtime) | `file-events-poison` keeps messages that failed 5 times, for inspection or replay |
| **Event Grid** | Managed push-based event routing service | Turns "a blob was created" into a call to the Function |
| **System topic** | Event Grid topic that represents events of an Azure resource (here the storage account) | `gilfest3c7dab-events` |
| **Event subscription** | Rule on a topic: which events (filters), to which endpoint, retry and dead-letter policy | `uploads-to-function`: BlobCreated in `uploads/` to `OnBlobCreated` |
| **Dead-lettering** | Event Grid stores events it couldn't deliver after all retries | Goes to the `eventgrid-deadletter` container |
| **Azure Functions** | Serverless code that runs when a trigger fires | `OnBlobCreated` (Event Grid trigger), `ProcessFileMessage` (queue trigger) |
| **Flex Consumption plan** | Newest serverless Functions plan: Linux, scales to zero and out per function, pay per use, VNet support, 512/2048/4096 MB instances, deployment package in blob storage | Hosts the Function App `gilfe-func-3c7dab` (FC1) |
| **Isolated worker model** | Function code runs in its own .NET process, separate from the Functions host | .NET 10 isolated |
| **Key Vault** | Managed store for secrets, keys and certificates | Holds `ExternalApiKey`. RBAC mode (access by Azure roles, not access policies) |
| **Managed identity** | Identity for an Azure resource, managed by Entra ID, no password. *System-assigned* lives and dies with the resource. *User-assigned* is a standalone resource | System-assigned: the Function (storage, queue, Key Vault) and the Event Grid topic (dead letters). User-assigned: the GitHub deployer |
| **Microsoft Entra ID** | Azure's identity service (formerly Azure AD) | Issues tokens for managed identities and for GitHub OIDC |
| **Application Insights** | Application monitoring: requests, traces, exceptions, custom events | `gilfe-ai-3c7dab`; custom events `FileQueued`, `FileRejected`, `FileFailed`, `FileProcessed` |
| **Log Analytics workspace** | Store and query engine behind Azure Monitor logs | Stores the Application Insights data (workspace-based) |
| **Scheduled query (log search) alert** | Alert rule that runs a KQL query on a schedule and fires on a threshold | Every 5 min: any `FileRejected`/`FileFailed` → alert |
| **Action group** | Who gets notified and how (e-mail, SMS, webhook...); a global resource | E-mails the owner |

## Concepts and tools

| Term | Meaning |
|---|---|
| **Trigger / binding** | Trigger = what starts a function (event, queue message). Binding = declarative connection to data. Here the queue is written with an SDK client, not an output binding, to control when nothing should be sent |
| **BlobCreated event** | Event Grid event with `subject` (container/blob path), `eventTime` and `data` (url, contentType, contentLength, api) |
| **Claim-check pattern** | Put a reference to large data in the message, not the data itself (the blob stays in storage) |
| **At-least-once delivery** | Event Grid and queues may deliver the same item more than once, so consumers must be idempotent (here: `eventId`, state checks) |
| **Visibility timeout / dequeue count** | A read queue message is hidden for a while. If it isn't deleted it reappears and its dequeue count goes up. After `maxDequeueCount` (5) it goes to poison |
| **HMAC-SHA256 signature** | Hash of the message keyed with a secret: proves who made it and that it wasn't changed |
| **RBAC role assignment** | Grants a role (set of permissions) to a principal at a scope (subscription, RG, resource) |
| **ABAC condition** | Extra rule on a role assignment. Here: the interview account may assign only a listed set of roles |
| **Control plane vs data plane** | Control plane = managing resources through ARM (create a vault, write a secret as a resource). Data plane = using the resource (read a secret, upload a blob). Separate permissions |
| **Shared key access** | Using the storage account key. Kept on only so a guest can upload test files; the apps use identities |
| **Bicep** | Azure's infrastructure-as-code language, compiled to ARM templates |
| **what-if** | ARM dry run: shows what a deployment would change and catches permission/policy errors first |
| **ARM (Azure Resource Manager)** | The API every Azure deployment and management call goes through |
| **OIDC / federated identity credential** | GitHub issues a signed token per workflow run. Entra trusts it for a matching repo/branch and returns an Azure token: no stored secret |
| **GitHub Actions** | CI/CD in GitHub; `.github/workflows/deploy-function.yml` |
| **KQL (Kusto Query Language)** | Query language of Log Analytics / Application Insights |
| **customEvents** | Application Insights table for events the code sends with `TelemetryClient.TrackEvent` |
| **Azurite** | Local emulator for Blob, Queue and Table storage |
| **host.json** | Functions host settings (logging, queue retries, encoding) |
| **`.azurefunctions` folder** | Metadata the .NET isolated SDK writes on publish. Flex refuses a zip without it at the root |
