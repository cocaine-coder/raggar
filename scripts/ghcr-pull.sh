#!/usr/bin/env bash
# Pull a ghcr.io image through a China-friendly proxy, then retag it to the original
# ghcr.io reference so `docker run ghcr.io/...` works unchanged.
#
# Why not daemon.json registry-mirrors? Those only mirror Docker Hub (docker.io).
# ghcr.io is a different registry and Docker has no daemon-level mirror for it, so the
# working approach is a proxy hostname prefix. This script does the prefix + retag so
# callers keep using the canonical ghcr.io name.
#
# Usage (inside WSL, where the docker daemon lives):
#   bash scripts/ghcr-pull.sh ghcr.io/cocaine-coder/raggar/pg-vector-roonga-gis:latest
# Override the proxy with GHCR_MIRROR, e.g. GHCR_MIRROR=ghcr.nju.edu.cn
set -euo pipefail

MIRROR="${GHCR_MIRROR:-ghcr.nju.edu.cn}"
ref="${1:?usage: ghcr-pull.sh <ghcr.io/image:tag>}"

case "$ref" in
  ghcr.io/*) proxied="${MIRROR}/${ref#ghcr.io/}" ;;
  *) echo "error: not a ghcr.io reference: $ref" >&2; exit 1 ;;
esac

echo "pulling via proxy: $proxied"
docker pull "$proxied"
docker tag "$proxied" "$ref"
echo "ready: $ref  (pulled via $MIRROR)"