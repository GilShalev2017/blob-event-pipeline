# AI sessions

Conversations with AI tools used during this task (required by the submission rules).

| Tool | What it was used for | Link |
|---|---|---|
| Claude | Design from the requirements, Function code, Bicep, deploy/test scripts, CI/CD, README, and fixing the deployment issues along the way (role-assignment condition, Flex zip packaging, Event Grid dead-letter role propagation, PowerShell quoting) | https://claude.ai/share/25667981-ba0d-4757-abca-5dc1933a58bd |

Note: during the session a generated demo API key appeared once in console output (a script bug, fixed in
`scripts/deploy.ps1`). That value was never stored in Key Vault: the deployment failed before it, and the
next run generated a new key.
