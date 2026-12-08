# Verification toolkit

```bash
tools/verify.sh          # everything, ~8 minutes
tools/verify.sh --quick  # skip the full-film runs
```

That is the entry point. It stops any leftover server, clears the scratch stores, builds, runs
the unit suite, exercises the CLI, the MCP server, the transport, two concurrent writers, the
mock Direct API and a full 98-page film, then prints one verdict. Logs land in
`/tmp/supocr-*.log`.

It cleans up after itself because the earlier version did not: a mock left listening on a fixed
port made the next run fail on that port, and the failure looked like a broken feature. The mock
now takes a free port chosen at run time, and `kill_servers.ps1` runs before and after.

Everything below answers one question. A check that passes for the wrong reason is the failure
mode this project kept producing, so each script asserts the observable result rather than
that a call returned.

## Suites

| Script | Question |
|---|---|
| `e2e_mcp.py` | do the 15 MCP tools work together: create, page, submit, review, export, rebuild, delete |
| `e2e_scale.py` | does a whole 98-page film land on the right cues, and does the SRT survive strict validation |
| `e2e_direct.py` | does a DeepSeek box land on the right slot (needs `mock_deepseek.py`) |
| `e2e_race.py` | do two processes writing one task lose anything |
| `e2e_rebuild.py` | does a layout change keep every row, decision and per-block state |

## Probes

Each of these exists because it caught a real defect.

| Script | Question | Defect it found |
|---|---|---|
| `probe_reimport.py` | what happens when a file is opened twice | 40 rows and a decision silently discarded |
| `probe_empty_reply.py` | what a reader returns when it can read nothing | page marked done while every row was empty |
| `probe_multi_region.py` | what happens to an event holding two text blocks | the second block overwrote the first |
| `probe_run_isolation.py` | can a batch built for one page set be stored against another | three concurrent runs mixed one film's dialogue into another's |
| `probe_damaged.py` | does one corrupt `task.json` hide the others | the whole task list failed |
| `probe_args.py` | what a wrong argument type does | `"1"` accepted as `1`, silently using a default |
| `probe_recovery.py` | a missing page image, an expired lease | an error that named no repair |
| `probe_rebuild_die.py` | a rebuild that throws mid-compose | the task left holding an empty document |
| `probe_rebuild_fail.py` | a rebuild whose source is gone | (behaved correctly; kept as a guard) |
| `probe_protocol.py` | malformed frames, 2 MB frame, stdin close | a bad frame answered with silence |
| `probe_utf8.py` | bytes that are not valid UTF-8 | corrupt bytes silently replaced, then acted on |
| `bad_inputs.py` | empty, truncated, non-SUP, doubled files | "0 events" for four different situations |
| `mutation_check.sh` | does breaking a rule actually fail a test | one invariant had no test at all |

## Support

| Script | Purpose |
|---|---|
| `mock_deepseek.py` | a `/v1/tools/ocr` mock driven by the page's own slot bands |
| `validate_srt.py` | reads a produced SRT independently of the writer and applies player rules |
| `check_manifest.py` | asserts the page manifest's region invariants |
| `make-icon.ps1` | draws the application icon (superseded by `tools/IconGen`) |
| `start-app.sh` / `stop-app.sh` | launch the desktop app, or stop it so its output can be rebuilt |
| `ui_click_test.ps1` | invokes a real button through UI Automation and reads the resulting file |
| `uia_buttons.ps1` / `uia_rects.ps1` / `uia_scan.ps1` | inspect the running window's element tree |
| `shotwin2.ps1` / `shotwin3.ps1` / `pixel_check.ps1` | window captures and a pixel sample, for geometry only |
| `fetch_pages.py` / `submit_agent_pages.py` | the agent channel by hand: fetch composed pages, transcribe, submit |
