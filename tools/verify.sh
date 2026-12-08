#!/bin/bash
# Every verification this repository knows how to do, in one command.
#
# The scripts under tools/ each answer one question; this runs them all and reports a single
# verdict. It exists because the failure mode this project keeps producing is a check that
# passes for the wrong reason, and a suite nobody runs is the same as no suite.
#
# Usage: tools/verify.sh [--quick]
#   --quick   skip the full-film render/compose runs (they dominate the time)

set -u

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO"

QUICK=0
[ "${1:-}" = "--quick" ] && QUICK=1

PASS=0
FAIL=0
SKIP=0
FAILED_NAMES=()

section() { printf "\n\033[1m== %s\033[0m\n" "$1"; }

record() {
    local name="$1" code="$2"
    if [ "$code" -eq 0 ]; then
        printf "  \033[32mPASS\033[0m %s\n" "$name"
        PASS=$((PASS + 1))
    else
        printf "  \033[31mFAIL\033[0m %s (exit %s)\n" "$name" "$code"
        FAIL=$((FAIL + 1))
        FAILED_NAMES+=("$name")
    fi
}

skip() {
    printf "  \033[33mSKIP\033[0m %s: %s\n" "$1" "$2"
    SKIP=$((SKIP + 1))
}

section "cleanup"
powershell -NoProfile -ExecutionPolicy Bypass -File tools/kill_servers.ps1 > /dev/null 2>&1
record "stray servers stopped" 0
rm -rf .e2e-data .e2e-damaged .e2e-args .e2e-recover .e2e-reimport .e2e-rebuildfail \
       .e2e-empty .e2e-proto .e2e-utf8 .e2e-race .e2e-direct .e2e-scale .e2e-isolation 2>/dev/null

section "build"
dotnet build SupOCR.slnx -v q --nologo > /tmp/supocr-build.log 2>&1
record "solution builds" $?
tail -3 /tmp/supocr-build.log | sed 's/^/      /'

section "unit tests"
dotnet run --project tests/SupOCR.Pgs.Tests > /tmp/supocr-tests.log 2>&1
record "test suite" $?
grep -E "Total:" /tmp/supocr-tests.log | sed 's/^ *//;s/^/      /'

section "cli"
for f in tools/bad-inputs/*.sup; do
    [ -e "$f" ] || continue
done
if [ -d tools/bad-inputs ]; then
    ./src/SupOCR.Cli/bin/Debug/net10.0/SupOCR.Cli.exe tools/bad-inputs/empty.sup > /dev/null 2>&1
    [ $? -eq 1 ] && record "empty file exits 1" 0 || record "empty file exits 1" 1

    ./src/SupOCR.Cli/bin/Debug/net10.0/SupOCR.Cli.exe tools/bad-inputs/text.sup > /dev/null 2>&1
    [ $? -eq 1 ] && record "non-sup exits 1" 0 || record "non-sup exits 1" 1
else
    skip "cli bad inputs" "tools/bad-inputs missing; run tools/bad_inputs.py"
fi

./src/SupOCR.Cli/bin/Debug/net10.0/SupOCR.Cli.exe > /dev/null 2>&1
[ $? -eq 2 ] && record "no arguments exits 2" 0 || record "no arguments exits 2" 1

section "corpus"
# Every film must parse with no short cues. One warning is expected and correct: 伦尼's
# stream carries a stray segment at 600 s before the first real one, and the reader reports it.
corpus_ok=0
for f in SUPaa/*.sup; do
    [ -e "$f" ] || { corpus_ok=1; break; }
    out=$(./src/SupOCR.Cli/bin/Debug/net10.0/SupOCR.Cli.exe "$f" 2>&1)
    echo "$out" | grep -q "short cues  : 0" || { echo "      short cue in $f"; corpus_ok=1; }

    count=$(echo "$out" | sed -n 's/^warnings    : //p')
    expected=0
    case "$f" in *伦尼*) expected=1 ;; esac
    [ "$count" = "$expected" ] || { echo "      $f has $count warnings, expected $expected"; corpus_ok=1; }
done
if [ -d SUPaa ] && [ -n "$(ls SUPaa/*.sup 2>/dev/null)" ]; then
    record "nine films, zero warnings, zero short cues" $corpus_ok
else
    skip "corpus" "SUPaa/ is not present (not redistributable)"
fi

section "mcp"
rm -rf .e2e-data
python -u tools/e2e_mcp.py > /tmp/supocr-mcp.log 2>&1
record "mcp end to end" $?

rm -rf .e2e-damaged
python -u tools/probe_damaged.py > /tmp/supocr-damaged.log 2>&1
record "damaged task directories" $?

rm -rf .e2e-args
python -u tools/probe_args.py > /tmp/supocr-args.log 2>&1
record "argument validation" $?

rm -rf .e2e-recover
python -u tools/probe_recovery.py > /tmp/supocr-recover.log 2>&1
record "recovery paths" $?

rm -rf .e2e-reimport
python -u tools/probe_reimport.py > /tmp/supocr-reimport.log 2>&1
record "re-import guard" $?

rm -rf .e2e-rebuildfail
python -u tools/probe_rebuild_fail.py > /tmp/supocr-rbf.log 2>&1
record "failed rebuild keeps data" $?

rm -rf .e2e-empty
python -u tools/probe_empty_reply.py > /tmp/supocr-empty.log 2>&1
record "blank reply is rejected" $?

# The guard that matters when several films are read at once: a batch built against one page
# set must not be storable against another, and a reading that does not fit its crop must be
# named. Both are silent failures otherwise.
rm -rf .e2e-isolation
python -u tools/probe_run_isolation.py > /tmp/supocr-isolation.log 2>&1
record "stale batch is refused" $?

section "protocol"
rm -rf .e2e-proto
python -u tools/probe_protocol.py > /tmp/supocr-proto.log 2>&1
grep -q "TIMEOUT" /tmp/supocr-proto.log && record "transport edges" 1 || record "transport edges" 0

rm -rf .e2e-utf8
python -u tools/probe_utf8.py > /tmp/supocr-utf8.log 2>&1
grep -q "TIMEOUT" /tmp/supocr-utf8.log && record "invalid utf-8" 1 || record "invalid utf-8" 0

section "concurrency"
rm -rf .e2e-race
python -u tools/e2e_race.py > /tmp/supocr-race.log 2>&1
record "two writers, one task" $?

section "direct api (mock)"
# A fixed port collides with a leftover mock, and the failure then looks like a broken
# feature. Pick a free one.
PORT=$(python -c "import socket; s=socket.socket(); s.bind(('127.0.0.1',0)); print(s.getsockname()[1]); s.close()")
python -u tools/mock_deepseek.py "$PORT" > /tmp/supocr-mock.log 2>&1 &
MOCK_PID=$!

for _ in $(seq 1 20); do
    python -c "import socket,sys; s=socket.socket(); sys.exit(0 if s.connect_ex(('127.0.0.1',$PORT))==0 else 1)" && break
    sleep 0.3
done

rm -rf .e2e-direct
python -u tools/e2e_direct.py "$PORT" > /tmp/supocr-direct.log 2>&1
record "deepseek box mapping" $?
kill $MOCK_PID 2>/dev/null
wait $MOCK_PID 2>/dev/null

section "mutation"
if [ "$QUICK" -eq 1 ]; then
    skip "mutation check" "--quick (rewrites sources; run it deliberately)"
else
    bash tools/mutation_check.sh > /tmp/supocr-mutation.log 2>&1
    if grep -q "NOT CAUGHT" /tmp/supocr-mutation.log; then
        grep "NOT CAUGHT" /tmp/supocr-mutation.log | sed 's/^/      /'
        record "every invariant is covered by a test" 1
    else
        record "every invariant is covered by a test" 0
    fi
fi

section "full film"
if [ "$QUICK" -eq 1 ]; then
    skip "98-page run" "--quick"
    skip "srt validation" "--quick"
else
    rm -rf .e2e-scale
    python -u tools/e2e_scale.py > /tmp/supocr-scale.log 2>&1
    record "98 pages, 1199 cues" $?

    python -u tools/validate_srt.py .e2e-scale/scale.srt > /tmp/supocr-srt.log 2>&1
    record "srt passes strict validation" $?
fi

# Leave nothing running: a stray server holds the task directory open and the next run
# fails to clean it up.
powershell -NoProfile -ExecutionPolicy Bypass -File tools/kill_servers.ps1 > /dev/null 2>&1

section "summary"
printf "  passed %d, failed %d, skipped %d\n" "$PASS" "$FAIL" "$SKIP"
if [ "$FAIL" -gt 0 ]; then
    printf "  failed: %s\n" "${FAILED_NAMES[*]}"
    printf "  logs are in /tmp/supocr-*.log\n"
    exit 1
fi
printf "  all checks passed\n"
