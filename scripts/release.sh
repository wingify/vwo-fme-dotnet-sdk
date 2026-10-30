#!/usr/bin/env bash
# Copyright 2024-2026 Wingify Software Pvt. Ltd.
#
# Pack and publish both brand NuGet packages, then tag.
# Skips if the tag already exists (safe for docs-only merges).
#
# Usage (CI — called by GitHub Actions):
#   ./scripts/release.sh
#
# Usage (local dry-run, no NuGet push, no tag push):
#   DRY_RUN=1 ./scripts/release.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

DRY_RUN="${DRY_RUN:-0}"
NUGET_SOURCE="${NUGET_SOURCE:-https://api.nuget.org/v3/index.json}"

WINGIFY_CSPROJ="WingifyFmeSdk.NetStandard2.0/WingifyFmeSdk.NetStandard2.0.csproj"
VWO_CSPROJ="VWOFmeSdk.NetStandard2.0/VWOFmeSdk.NetStandard2.0.csproj"

read_csproj_version() {
  local file="$1"
  local version
  version=$(sed -n 's/^[[:space:]]*<Version>\([^<]*\)<\/Version>.*/\1/p' "${file}" | head -n 1)
  if [ -z "${version}" ]; then
    echo "ERROR: Could not read <Version> from ${file}" >&2
    exit 1
  fi
  echo "${version}"
}

WINGIFY_VERSION=$(read_csproj_version "${WINGIFY_CSPROJ}")
VWO_VERSION=$(read_csproj_version "${VWO_CSPROJ}")
VERSION="${WINGIFY_VERSION}"
TAG="v${VERSION}"

echo "=== Version: ${VERSION} / Tag: ${TAG} ==="
echo "=== Wingify.FME.Sdk=${WINGIFY_VERSION} / VWO.FME.Sdk=${VWO_VERSION} ==="

if [ "${WINGIFY_VERSION}" != "${VWO_VERSION}" ]; then
  echo "ERROR: Version mismatch between csproj files: Wingify=${WINGIFY_VERSION} VWO=${VWO_VERSION}"
  exit 1
fi

if [[ "${VERSION}" == *-SNAPSHOT ]] || [[ "${VERSION}" == *-* ]]; then
  echo "ERROR: Refusing to release non-stable version ${VERSION}"
  exit 1
fi

if git ls-remote --tags origin "${TAG}" | grep -q "refs/tags/${TAG}$"; then
  echo "Tag ${TAG} already exists on origin. Skipping release."
  exit 0
fi

if [ "${DRY_RUN}" != "1" ] && [ -z "${NUGET_API_KEY:-}" ]; then
  echo "ERROR: NUGET_API_KEY is required unless DRY_RUN=1"
  exit 1
fi

NUPKG_DIR="${ROOT}/nupkgs"
WINGIFY_NUPKG="${NUPKG_DIR}/Wingify.FME.Sdk.${VERSION}.nupkg"
VWO_NUPKG="${NUPKG_DIR}/VWO.FME.Sdk.${VERSION}.nupkg"

pack_brand() {
  local brand="$1"
  local csproj="$2"
  local nupkg="$3"

  echo "=== Packing ${brand} ==="
  # GeneratePackageOnBuild=true in the csproj makes `dotnet pack` skip the build,
  # so it packs whatever the `dotnet build` step below produced.
  dotnet pack "${csproj}" -c Debug -p:TargetFrameworks=netstandard2.0 -o "${NUPKG_DIR}"

  if [ ! -f "${nupkg}" ]; then
    echo "ERROR: Expected package not found: ${nupkg}"
    exit 1
  fi
  echo "=== Packed ${nupkg} ==="
}

publish_brand() {
  local brand="$1"
  local nupkg="$2"

  echo "=== Publishing ${brand} to NuGet ==="
  if [ "${DRY_RUN}" = "1" ]; then
    echo "=== DRY_RUN: skipping nuget push for ${brand} ==="
    echo "Would run: dotnet nuget push ${nupkg} -s ${NUGET_SOURCE} --skip-duplicate"
  else
    # --skip-duplicate allows safe retry if Wingify already published and VWO failed.
    dotnet nuget push "${nupkg}" \
      --api-key "${NUGET_API_KEY}" \
      --source "${NUGET_SOURCE}" \
      --skip-duplicate
  fi
}

echo "=== Restoring solution ==="
dotnet restore

# Matches previous manual releases: Debug build, netstandard2.0 only (csproj also targets net6.0).
echo "=== Building solution (Debug, netstandard2.0) ==="
dotnet build -f netstandard2.0 -c Debug

# Wingify first, then VWO. Tag only after both succeed.
# If VWO push fails, Wingify may already be on NuGet — retry VWO only; do not bump version.
pack_brand "wingify" "${WINGIFY_CSPROJ}" "${WINGIFY_NUPKG}"
publish_brand "Wingify.FME.Sdk" "${WINGIFY_NUPKG}"

pack_brand "vwo" "${VWO_CSPROJ}" "${VWO_NUPKG}"
publish_brand "VWO.FME.Sdk" "${VWO_NUPKG}"

if [ "${DRY_RUN}" = "1" ]; then
  echo "=== DRY_RUN: skipping tag push ==="
else
  if [ -n "${CI:-}" ]; then
    git config user.name "github-actions[bot]"
    git config user.email "github-actions[bot]@users.noreply.github.com"
  fi

  if git tag -l "${TAG}" | grep -q "^${TAG}$"; then
    echo "Removing stale local tag ${TAG}"
    git tag -d "${TAG}"
  fi

  git tag -a "${TAG}" -m "Release ${VERSION}"
  git push origin "${TAG}"
  echo "=== Pushed tag ${TAG} ==="
fi

echo "=== Release ${VERSION} done ==="
echo "=== Published: Wingify.FME.Sdk ${VERSION} and VWO.FME.Sdk ${VERSION} ==="
