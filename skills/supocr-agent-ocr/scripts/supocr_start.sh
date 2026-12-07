#!/usr/bin/env bash
# Resolves a subtitle file by name and prepares a run.
#
# The agent names a film, not a path. This finds the file, derives a stable task id, creates
# the task through MCP, and prints the one JSON object the rest of the pipeline needs.
#
#   supocr_start.sh "成功的滋味"
#   supocr_start.sh "成功的滋味" --mode document
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# Same resolution as supocr_pipeline.py: walk up looking for the MCP project, so the copy
# inside the repo and the copy installed under the host's skills directory both work. An
# explicit SUPOCR_REPO always wins.
if [ -n "${SUPOCR_REPO:-}" ]; then
  REPO="$SUPOCR_REPO"
else
  REPO=""
  PROBE="$HERE"
  for _ in 1 2 3 4 5 6; do
    if [ -d "$PROBE/src/SupOCR.Mcp" ]; then REPO="$PROBE"; break; fi
    PROBE="$(dirname "$PROBE")"
  done
  [ -n "$REPO" ] || REPO="$HOME/Documents/SUPTOSRT"
fi

SEARCH="${SUPOCR_SUBTITLES:-${REPO}/SUPaa}"
NAME="${1:-}"
MODE="${2:---mode agent}"
MODE="${MODE#--mode }"

if [ -z "$NAME" ]; then
  echo '{"error":"usage: supocr_start.sh \"film name\" [--mode agent|document|compact]"}' >&2
  exit 2
fi

# Match on any part of the file name; the corpus names carry the original title as well as
# the Chinese one, and the caller should not have to reproduce the exact bytes.
mapfile -t HITS < <(find "$SEARCH" -maxdepth 1 -type f -iname '*.sup' -iname "*${NAME}*" | sort)

if [ "${#HITS[@]}" -eq 0 ]; then
  echo "{\"error\":\"no .sup under $SEARCH matches '$NAME'\"}" >&2
  exit 1
fi
if [ "${#HITS[@]}" -gt 1 ]; then
  printf '{"error":"ambiguous name, %d files match","candidates":[%s]}\n' \
    "${#HITS[@]}" \
    "$(printf '"%s",' "${HITS[@]}" | sed 's/,$//')" >&2
  exit 1
fi

FILE="${HITS[0]}"

# A task id has to be stable across steps and safe as a directory name. Take the ASCII words
# from the stem; a name that yields nothing but digits (a Chinese title plus a year, which is
# most of the corpus) falls back to a hash, because "1997" is a task id nobody can recognise
# and two films from the same year would collide.
STEM="$(basename "$FILE" .sup)"
ID="$(printf '%s' "$STEM" | tr -cs 'A-Za-z0-9' '-' | sed 's/^-*//; s/-*$//' | cut -c1-40 | tr 'A-Z' 'a-z')"
if [ -z "$ID" ] || ! printf '%s' "$ID" | grep -q '[a-z]'; then
  ID="task-$(printf '%s' "$STEM" | md5sum | cut -c1-8)"
fi

python "$HERE/supocr_pipeline.py" start --file "$FILE" --task-id "$ID" --mode "$MODE" \
  | python -c 'import json,sys; r=json.load(sys.stdin); r["file"]=sys.argv[1]; print(json.dumps(r,ensure_ascii=False))' "$FILE"
