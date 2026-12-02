# 0006: Phase 1 platforms and authentication

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Decision

| Platform | Authentication |
|---|---|
| SQL Server / Azure SQL | Microsoft Entra interactive (browser), Azure CLI credential, SQL username/password |
| MySQL | Username/password; Entra interactive and Azure CLI from decision 0014 |
| SQLite | File path, no authentication |
| PostgreSQL | Username/password (decision 0010); Entra interactive and Azure CLI (decision 0014) |

Both Entra modes get tokens from Azure.Identity (`InteractiveBrowserCredential`,
`AzureCliCredential`) and hand them to SqlClient through `SqlConnection.AccessTokenCallback`,
rather than using SqlClient's own `Authentication=Active Directory Interactive` mode, because:

- the interactive sign-in is remembered across app restarts (persistent MSAL token cache plus a
  stored authentication record per connection), where SqlClient's built-in mode prompts again in
  every new process;
- both modes go through one code path, and the same tokens can serve other Azure platforms later.

## Consequences

- Entra modes cannot be covered by automated tests; they are checked by hand on each OS.
- Optional tenant ID per connection; the username doubles as the login hint for interactive sign-in.
- Azure.Identity 1.21 is a thin package; its credential types ship in Azure.Core 1.53, which also
  brings the MSAL extensions used for secret storage (decision 0007).
