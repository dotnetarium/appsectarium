#!/usr/bin/env bash
set -euo pipefail

version="${GITHUB_REF_NAME#v}"
script_dir="$(dirname "${BASH_SOURCE[0]}")"
downloaded="$(mktemp -d)"
trap 'rm -rf -- "$downloaded"' EXIT

push_tool() {
  dotnet nuget push "$1.$version.nupkg" \
    --api-key "$NUGET_API_KEY" --source https://api.nuget.org/v3/index.json --skip-duplicate
}

verify_tool() {
  local id="$1"
  local package="$id.$version.nupkg"
  local feed_id="${id,,}"
  echo "Waiting for $package on NuGet.org"
  if ! curl --fail --silent --show-error --retry 240 --retry-delay 15 \
    --retry-all-errors --retry-max-time 3600 --connect-timeout 10 --max-time 90 \
    "https://api.nuget.org/v3-flatcontainer/$feed_id/$version/$feed_id.$version.nupkg" \
    --output "$downloaded/$package"; then
    echo "::error::Could not download $package from NuGet.org after retries."
    return 1
  fi
  python3 "$script_dir/dotnet_tool_package.py" "$package" "$downloaded/$package"
}

case "${1:-}" in
  native)
    native_tools=(Appsectarium.linux-x64 Appsectarium.win-x64 Appsectarium.osx-x64 Appsectarium.osx-arm64)
    # Submit every native package before waiting for NuGet's validation and indexing.
    for id in "${native_tools[@]}"; do
      push_tool "$id"
    done

    verification_pids=()
    for id in "${native_tools[@]}"; do
      verify_tool "$id" &
      verification_pids+=("$!")
    done
    verification_failed=0
    for pid in "${verification_pids[@]}"; do
      wait "$pid" || verification_failed=1
    done
    exit "$verification_failed"
    ;;
  main)
    push_tool Appsectarium
    verify_tool Appsectarium
    ;;
  *)
    echo "Usage: bash publish-nuget-tools.sh native|main" >&2
    exit 2
    ;;
esac
