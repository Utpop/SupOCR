#!/bin/bash
# Mutation check: break a rule on purpose and confirm a test fails.
#
# A test that passes when the behaviour it describes is broken is worse than no test: it buys
# false confidence. This flips each invariant in turn, runs the suite, and requires a failure.
# Anything that survives is either untested or asserted in a way that cannot fail.

set -u
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO"

# This script rewrites source files. Two copies running at once restore each other's files
# mid-mutation and produce meaningless results, so it refuses to start if another run is live.
# This script restores src/ with git on exit, so an uncommitted change would be destroyed.
# It refuses to start on a dirty tree rather than deleting work it did not make.
if [ -n "$(git status --porcelain -- src)" ]; then
    echo "src/ has uncommitted changes; commit or stash them before running the mutation check" >&2
    git status --short -- src >&2
    exit 1
fi

LOCK=/tmp/supocr-mutation.lock
if ! mkdir "$LOCK" 2>/dev/null; then
    echo "another mutation run is in progress ($LOCK); remove it if that is stale" >&2
    exit 1
fi

cleanup() {
    rm -rf "$LOCK"
    # Safe because the script refused to start on a dirty tree: everything under src/ was
    # committed when it began, so git can only undo this script's own mutations.
    git checkout -- src 2>/dev/null
}
trap cleanup EXIT

run_suite() {
    dotnet run --project tests/SupOCR.Pgs.Tests > /tmp/mut.log 2>&1
    grep -E "Total:" /tmp/mut.log | tail -1
}

mutate() {
    local name="$1" file="$2" from="$3" to="$4"

    if ! grep -qF "$from" "$file"; then
        printf "  %-46s SKIP (pattern not found)\n" "$name"
        return
    fi

    cp "$file" /tmp/mut-backup
    python - "$file" "$from" "$to" <<'PY'
import sys
path, old, new = sys.argv[1], sys.argv[2], sys.argv[3]
text = open(path, encoding="utf-8").read()
open(path, "w", encoding="utf-8").write(text.replace(old, new, 1))
PY

    if ! dotnet build SupOCR.slnx -v q --nologo > /tmp/mut-build.log 2>&1; then
        printf "  %-46s SKIP (does not compile)\n" "$name"
        cp /tmp/mut-backup "$file"
        return
    fi

    out=$(dotnet run --project tests/SupOCR.Pgs.Tests 2>&1)
    failed=$(echo "$out" | grep -oE "Failed: +[0-9]+" | grep -oE "[0-9]+" | head -1)

    if [ "${failed:-0}" -gt 0 ]; then
        printf "  %-46s caught (%s failures)\n" "$name" "$failed"
    else
        printf "  %-46s NOT CAUGHT <-- blind spot\n" "$name"
    fi

    cp /tmp/mut-backup "$file"
}

echo "== mutation check =="

# 1. an unknown label must be rejected, never guessed
mutate "unknown label accepted" \
    "src/SupOCR.Application/TaskService.cs" \
    'if (!byLabel.TryGetValue(label, out var slot))' \
    'if (!byLabel.TryGetValue(label, out var slot) && byLabel.Count > 0) { slot = byLabel.Values.First(); } else if (!byLabel.TryGetValue(label, out slot))'

# 2. blank text must be rejected
mutate "blank text accepted" \
    "src/SupOCR.Application/TaskService.cs" \
    'if (string.IsNullOrWhiteSpace(text))' \
    'if (false)'

# 3. a page with no readable rows must stay pending
mutate "empty page marked submitted" \
    "src/SupOCR.Application/TaskService.cs" \
    'if (anyText)' \
    'if (true)'

# 4. re-import must be refused
mutate "re-import allowed" \
    "src/SupOCR.Application/TaskService.cs" \
    'if (!options.AllowOverwrite)' \
    'if (false)'

# 5. export must not replace an existing file
mutate "export overwrites silently" \
    "src/SupOCR.Application/TaskService.cs" \
    'if (!allowOverwrite && outputPath is not null && File.Exists(outputPath))' \
    'if (false)'

# 6. overlapping cues must be trimmed
mutate "overlap left in the srt" \
    "src/SupOCR.Application/TaskService.cs" \
    'if (current.Event.EndPts > nextStart) current.Event.EndPts = nextStart;' \
    ''

# 7. a leading fade run must not become a short cue
mutate "leading transient kept" \
    "src/SupOCR.Domain/EventMerger.cs" \
    'if (span < TransientThresholdPts && cleaned.Count == 0)' \
    'if (false)'

# 8. region keys must keep two blocks apart
mutate "second block overwrites first" \
    "src/SupOCR.Application/TaskDocument.cs" \
    'regionIndex <= 0 ? eventId : eventId + "^" + regionIndex' \
    'eventId'

# 9. a wrong argument type must be refused
mutate "wrong int type accepted" \
    "src/SupOCR.Mcp/SupServer.cs" \
    'if (node is JsonValue value && value.TryGetValue<int>(out var number)) return number;' \
    'if (true) return fallback;'

mutate "wrong string type accepted" \
    "src/SupOCR.Mcp/SupServer.cs" \
    'if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;' \
    'if (true) return null;'

# 10. layout must keep every slot inside the canvas
mutate "oversized slot not shrunk" \
    "src/SupOCR.Rendering/PageComposer.cs" \
    'if (w > usableWidth)' \
    'if (false)'

mutate "slot allowed past the canvas bottom" \
    "src/SupOCR.Rendering/PageComposer.cs" \
    'if (y + slotHeight > o.CanvasHeight) break;' \
    'if (false) break;'

# 11. a lease must stay exclusive
mutate "lease handed out twice" \
    "src/SupOCR.Application/TaskService.cs" \
    '(exclude is null || !exclude.Contains(p.PageNumber)) &&' \
    ''

mutate "submitted page keeps its lease" \
    "src/SupOCR.Application/TaskService.cs" \
    'page.LeaseOwner = null;' \
    ''

# 12. RLE runs must be clipped, not overflow the row
mutate "rle run overflows the row" \
    "src/SupOCR.Pgs/PgsRleDecoder.cs" \
    'length = width - x;' \
    'length = Math.Max(length, width);'

# 13. colour conversion must keep its channels and range
mutate "cr and cb swapped" \
    "src/SupOCR.Pgs/PgsPalette.cs" \
    'double cbD = cb - 128.0;' \
    'double cbD = cr - 128.0;'

mutate "studio range not expanded" \
    "src/SupOCR.Pgs/PgsPalette.cs" \
    'double yy = y is >= 16 and <= 235 ? (y - 16) * 255.0 / 219.0 : y;' \
    'double yy = y;'

# 14. a cropped object must be offset from its window
mutate "cropped object ignores its window" \
    "src/SupOCR.Pgs/PgsCompositionObject.cs" \
    'window.X + (o.Cropped ? o.Crop.X : 0)' \
    '(o.Cropped ? o.Crop.X : window.X)'

# 15. a palette update must not become an event of its own
mutate "palette update becomes an event" \
    "src/SupOCR.Pgs/PgsDecoder.cs" \
    'if (pendingPcs.PaletteUpdateOnly)' \
    'if (false)'

# 16. the composition's palette id must be honoured
mutate "palette id ignored" \
    "src/SupOCR.Pgs/PgsDecoder.cs" \
    '_palettes.TryGetValue(pendingPcs.PaletteId, out var named)' \
    'false && _palettes.TryGetValue(pendingPcs.PaletteId, out var named)'

# 17. a backward timestamp jump must be reported
mutate "spliced timestamps accepted silently" \
    "src/SupOCR.Pgs/SupReader.cs" \
    'if (previousPts >= 0 && pts < previousPts - BackwardTolerance)' \
    'if (false)'

# 18. a failed object decode must be reported
mutate "undecodable object dropped silently" \
    "src/SupOCR.Pgs/PgsDecoder.cs" \
    'warnings.AddRange(_objectWarnings.Distinct().Take(5));' \
    'warnings.AddRange(Array.Empty<string>());'

# 19. a failed page must not be retried forever within one run
mutate "failed page retried forever" \
    "src/SupOCR.Application/OcrRunner.cs" \
    'attempted.Add(page.PageNumber);' \
    ''

# 11. two blocks of one event must not be exported as two cues
mutate "regions exported separately" \
    "src/SupOCR.Application/TaskService.cs" \
    'GroupBy(i => i.EventId)' \
    'GroupBy(i => (i.EventId, i.RegionIndex))'

# 25. a saved key must not sit on disk in the clear
# The replacement has to compile: an earlier version short-circuited a call whose out
# parameter then had no definite assignment, and the run reported SKIP instead of a result.
mutate "api key written in the clear" \
    "src/SupOCR.Application/ApiSettings.cs" \
    'return Dpapi.TryProtect(value, out var protectedText)
            ? ProtectedPrefix + protectedText
            : PlainPrefix + value;' \
    'return PlainPrefix + value;'

dotnet build SupOCR.slnx -v q --nologo > /dev/null 2>&1
rm -rf "$LOCK"
trap - EXIT
git checkout -- src 2>/dev/null
echo "== done; sources restored =="
git status --porcelain -- src | head -5
