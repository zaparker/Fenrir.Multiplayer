#!/usr/bin/env bash
# Packs this fork into its local NuGet feed (dist/nuget), which sibling repositories use as the source of
# the Fenrir.Multiplayer package. They call this script before restore when the version they pin is missing.
#
# Usage:
#   tools/pack-local.sh                      # pack the version of this checkout, unless it is already packed
#   tools/pack-local.sh --version 1.0.27.1   # same, but fail if this checkout has a different version
#   tools/pack-local.sh --force              # pack even if the package exists
#
# NuGet caches packages by version, so consumers do not see a package that was rebuilt with --force until
# it is removed from ~/.nuget/packages/fenrir.multiplayer. Increase the version instead (see README.md).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
feed_dir="$repo_root/dist/nuget"
staging_dir="$repo_root/dist/.nuget-staging"
lock_dir="$repo_root/dist/.pack.lock"
lock_timeout="${PACK_LOCK_TIMEOUT:-300}"

expected=""
force=false
while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) expected="${2:?--version needs a value}"; shift 2 ;;
        --force) force=true; shift ;;
        *) echo "usage: tools/pack-local.sh [--version <version>] [--force]" >&2; exit 2 ;;
    esac
done

if [[ "$force" == false && -n "$expected" && -f "$feed_dir/Fenrir.Multiplayer.$expected.nupkg" ]]; then
    exit 0
fi

version="$(sed -nE 's|.*<Version>([^<]+)</Version>.*|\1|p' "$repo_root/source/Fenrir.Multiplayer/Fenrir.Multiplayer.csproj")"
if [[ -n "$expected" && "$version" != "$expected" ]]; then
    echo "error: Fenrir.Multiplayer $expected is needed, but $repo_root has version $version." >&2
    echo "Check out the matching commit of the zaparker/main branch there, or update the pin. Not packing." >&2
    exit 1
fi

package="$feed_dir/Fenrir.Multiplayer.$version.nupkg"
if [[ "$force" == false && -f "$package" ]]; then
    exit 0
fi

# A solution restore can call this script from many projects at once. mkdir is atomic, also on macOS.
mkdir -p "$feed_dir"
waited=0
until mkdir "$lock_dir" 2>/dev/null; do
    if (( waited >= lock_timeout )); then
        echo "error: gave up waiting for $lock_dir. Remove it if no other pack is running." >&2
        exit 1
    fi
    sleep 1
    waited=$((waited + 1))
done
trap 'rm -rf "$lock_dir" "$staging_dir"' EXIT
trap 'exit 143' INT TERM

# Another process may have packed it while this one waited
if [[ "$force" == false && -f "$package" ]]; then
    exit 0
fi

echo "Packing Fenrir.Multiplayer $version from $repo_root" >&2
cd "$repo_root/source"
# GeneratePackageOnBuild makes pack skip the build, which fails in a fresh clone
dotnet pack Fenrir.Multiplayer -c Release -p:GeneratePackageOnBuild=false -o "$staging_dir" >&2
mv -f "$staging_dir/Fenrir.Multiplayer.$version.nupkg" "$package"
