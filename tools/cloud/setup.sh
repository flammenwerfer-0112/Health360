#!/usr/bin/env bash
# Setup script for Claude Code cloud environments (claude.ai/code).
# Paste into the environment's "Setup script" field, or run `bash tools/cloud/setup.sh`.
# Installs what the checks in AGENTS.md need: the .NET SDK from global.json, and Postgres + pgTAP
# for `tools/db/test-local.sh`, which needs no Docker.
# It runs before the repo's env vars are available, so it reads no secrets.
set -euo pipefail

cd "${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null || pwd)}"

# Postgres server + pgTAP for tools/db/test-local.sh, in the major version Supabase runs.
PG_MAJOR="$(sed -n 's/^major_version *= *\([0-9]*\).*/\1/p' supabase/config.toml | head -1)"
PG_FALLBACK=16 # in Ubuntu 24.04's own archive
install_postgres() {
  apt-get install -y -qq "postgresql-$1" "postgresql-$1-pgtap" libtap-parser-sourcehandler-pgtap-perl >/dev/null
}
if ! command -v pg_prove >/dev/null || [ ! -x "/usr/lib/postgresql/$PG_MAJOR/bin/initdb" ]; then
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  PGDG_LIST=/etc/apt/sources.list.d/pgdg.list
  if ! apt-cache show "postgresql-$PG_MAJOR-pgtap" >/dev/null 2>&1; then
    # Not in the distribution: use PostgreSQL's own archive, whose signing key ships in postgresql-common.
    apt-get install -y -qq postgresql-common ca-certificates >/dev/null
    echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc]" \
      "https://apt.postgresql.org/pub/repos/apt $(. /etc/os-release && echo "$VERSION_CODENAME")-pgdg main" > "$PGDG_LIST"
    apt-get update -qq || true # a failure shows up in the install below
  fi
  if ! install_postgres "$PG_MAJOR"; then
    echo "WARNING: Postgres $PG_MAJOR is not installable (is apt.postgresql.org allowed?); using $PG_FALLBACK." >&2
    rm -f "$PGDG_LIST"
    apt-get update -qq
    install_postgres "$PG_FALLBACK"
  fi
fi

# .NET SDK pinned in global.json (MAUI workloads are not installed; Health360.Core.slnf builds without them).
SDK_VERSION="$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' global.json | head -1)"
export DOTNET_ROOT="$HOME/.dotnet"
if ! "$DOTNET_ROOT/dotnet" --list-sdks 2>/dev/null | grep -q "^$SDK_VERSION "; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --version "$SDK_VERSION" --install-dir "$DOTNET_ROOT" --no-path
fi

# Put the tools on PATH for later shells, two ways:
# - Shells that source ~/.bashrc: the line goes at its top, because the stock file returns early when
#   non-interactive, so an appended line would never run there.
# - Shells that read no profile (a plain `bash -c` without BASH_ENV): link dotnet into /usr/local/bin.
PROFILE_LINE='export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1'
if [ "$(head -n 1 "$HOME/.bashrc" 2>/dev/null)" != "$PROFILE_LINE" ]; then
  BASHRC_TMP="$(mktemp)"
  echo "$PROFILE_LINE" > "$BASHRC_TMP"
  if [ -e "$HOME/.bashrc" ]; then
    # grep exits 1 when no other lines remain; any other failure aborts before ~/.bashrc is touched.
    grep -vxF "$PROFILE_LINE" "$HOME/.bashrc" >> "$BASHRC_TMP" || [ $? -eq 1 ]
  fi
  cat "$BASHRC_TMP" > "$HOME/.bashrc"
  rm -f "$BASHRC_TMP"
fi
LINK=/usr/local/bin/dotnet
if { [ ! -e "$LINK" ] && [ ! -L "$LINK" ]; } || [ "$(readlink "$LINK" 2>/dev/null)" = "$DOTNET_ROOT/dotnet" ]; then
  if [ -w /usr/local/bin ]; then ln -sfn "$DOTNET_ROOT/dotnet" "$LINK"; fi
else
  echo "Note: left existing $LINK in place; shells without ~/.bashrc may run a different dotnet." >&2
fi
eval "$PROFILE_LINE"

# Dependencies, locked as in CI, so setup never rewrites a lock file. A stale lock file only warns:
# as an environment's setup script, a failure here would stop the session that could fix it.
dotnet restore Health360.Core.slnf -p:ContinuousIntegrationBuild=true \
  || echo "WARNING: locked restore failed (see above). NU1004 means a packages.lock.json is out of date." >&2

echo "Health360 setup done: dotnet $(dotnet --version)"
