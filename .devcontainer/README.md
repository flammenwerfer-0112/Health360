# Health360 in GitHub Codespaces

The Dev Container uses Ubuntu 26.04, .NET SDK 11.0.101, and Docker-in-Docker.
`postCreateCommand` installs Supabase CLI **2.122.0** (matching GitHub Actions CI) and restores the core solution.
It does **not** start Supabase, PowerSync, or any other Docker services.

**After an SDK update, rebuild the container.** `global.json` pins the SDK exactly (`rollForward: disable`), and an SDK update (from Dependabot or `tools/ci/sync-sdk-pin.sh`) changes `devcontainer.json` to match. A container built before the update still has the old SDK, so every `dotnet` command fails with "A compatible .NET SDK was not found". Run **Codespaces: Rebuild Container** (or **Dev Containers: Rebuild Container** locally) from the command palette after pulling such a change. New Codespaces get the right SDK automatically.

From the repository root, start services only when backend or sync work needs them:

```bash
bash tools/codespaces/start-local-services.sh
```

A Codespaces-only Compose override disables PowerSync automatic restarts when the Docker daemon restarts. The script starts the reduced Supabase stack used by CI (including Auth, REST, PostgreSQL, and Storage), reads the **local** JWT secret without printing it, and launches PowerSync with Docker Compose. Supabase API is on port 54321, Mailpit on 54324, and PowerSync on 8080. The database is on 54322 inside the Codespace.

When finished:

```bash
bash tools/codespaces/stop-local-services.sh
```

This stops services without deleting their persistent volumes. Rebuilds or deletion of the Codespace may affect local data; never use local data as a production backup.

To reinstall the pinned CLI without starting services:

```bash
bash tools/codespaces/install-supabase-cli.sh
```

Check versions and run core tests:

```bash
supabase --version  # 2.122.0
dotnet --version    # 11.0.101
dotnet test --solution Health360.Core.slnf
```

CI continues to run its own Supabase and PowerSync jobs. The standalone `tools/cloud/setup.sh` remains intended for Claude Code's Docker-free cloud environment, not Codespaces.
