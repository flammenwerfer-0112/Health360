#!/usr/bin/env bash
# Brings the repository in line with the .NET SDK version in global.json, after Dependabot
# (or a person) changes it:
#   - checks that the MAUI workload set pinned in ci.yml is from the same feature band,
#   - updates the SDK version the dev container installs,
#   - refreshes the NuGet lock files, whose implicit Microsoft.NET.ILLink.Tasks reference
#     follows the SDK (docs/phase0b.md), and checks that locked restore then passes.
# Run from the repository root with the new SDK installed. Needs jq.
set -euo pipefail

sdk="$(jq -r '.sdk.version' global.json)"
if [[ ! "$sdk" =~ ^[0-9]+\.[0-9]+\.[0-9]{3}$ ]]; then
  echo "global.json has an unexpected SDK version: '$sdk'" >&2
  exit 1
fi
if [[ "$(dotnet --version)" != "$sdk" ]]; then
  echo "dotnet --version is $(dotnet --version), but global.json pins $sdk. Install that SDK first." >&2
  exit 1
fi

# Feature band: major.minor and the hundreds digit of the patch (10.0.404 -> 10.0.4xx).
# Workload sets can have a fourth part (10.0.405.2 -> 10.0.4xx).
band() { sed -E 's/\.([0-9])[0-9]{2}(\.[0-9]+)?$/.\1xx/' <<< "$1"; }

workloads="$(grep -oE 'workload install [^#]*--version [0-9.]+' .github/workflows/ci.yml | grep -oE '[0-9.]+$' | sort -u)"
if [[ -z "$workloads" ]]; then
  echo "No 'dotnet workload install ... --version' found in .github/workflows/ci.yml." >&2
  exit 1
fi
for w in $workloads; do
  if [[ "$(band "$w")" != "$(band "$sdk")" ]]; then
    echo "SDK $sdk is in feature band $(band "$sdk"), but ci.yml installs MAUI workload set $w ($(band "$w"))." >&2
    echo "A new feature band needs a workload set chosen by hand: update the --version in ci.yml" >&2
    echo "(and docs/phase0b.md) to a workload set of that band, then run this script again." >&2
    exit 1
  fi
done

# The dev container's SDK, and the version its README names.
sed -i -E "s/(\"version\": \")[0-9]+\.[0-9]+\.[0-9]+(\")/\1${sdk}\2/" .devcontainer/devcontainer.json
sed -i -E "s/(\.NET SDK )[0-9]+\.[0-9]+\.[0-9]{3}/\1${sdk}/; s/(dotnet --version +# )[0-9]+\.[0-9]+\.[0-9]{3}/\1${sdk}/" .devcontainer/README.md

# Lock files: re-resolve with the new SDK, then prove CI's locked restore accepts them.
dotnet restore Health360.Core.slnf --force-evaluate
dotnet restore Health360.Core.slnf -p:ContinuousIntegrationBuild=true

echo "Synced to SDK $sdk (workload set $workloads)."
