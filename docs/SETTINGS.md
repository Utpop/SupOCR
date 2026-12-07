# Where the credentials live

Both optional channels need an endpoint and a key. Until the settings page existed they were
asked for in the run dialog every time, which for a film reviewed over several sessions meant
retyping the same key before every run.

## The page

Toolbar, second row, `设置`. One dialog, three groups, one Save button:

| Group | Fields | Used by |
|---|---|---|
| 文档 OCR | endpoint, key | `自动识别` → `DeepSeekOcrEngine`, billed per page |
| 聊天视觉模型 | endpoint, model, key | `自动识别` → `OpenAiCompatibleOcrEngine`, billed per token |
| AI 校对 | endpoint, model, key, batch size | `AI 校对` → `OpenAiCompatibleProofreadingEngine` |

The run dialogs are filled from these values and write back whatever was used, so a change made
once is the default from then on. Neither dialog is required to be opened first.

## What the file says

`settings.json` sits beside `tasks/` in the data root — the same root the task store uses,
which is the one the user already chose with `SUPOCR_DATA`. It is not in the user profile,
because the tool is portable and its data root already answers "where does this live".

Keys are protected with DPAPI (`CryptProtectData`) and written as `dpapi:<base64>`. The
ciphertext is tied to the Windows account that saved it: copied to another machine or another
profile it decrypts to nothing, and the settings page says so rather than implying more than it
does. When the platform refuses to protect the value, the entry is written as `plain:<text>`
and the dialog warns that it is in the clear — a page that claims encryption it does not have
is worse than one that never mentions it.

`CRYPTPROTECT_UI_FORBIDDEN` is set on both calls. Without it a protection failure can raise a
system prompt, which would hang a save nobody is watching.

## Failure behaviour

- **Missing file** → defaults: the document endpoint, empty keys, batch size 60.
- **Unparseable file** → defaults. The cost is retyping a key; the cost of throwing is an app
  that will not open.
- **Save failure** → reported in the status bar, run continues. The credentials are already in
  memory, and losing them at the next launch is a smaller harm than refusing the work.
- **Unrecognised key marker** → read as written, so a hand-edited file works.

## Verified

`ApiSettingsTests` (6 tests) pins the round trip, the absence of the plaintext key in the file,
the damaged-file fallback, empty keys staying empty, and the hand-edited `plain:` form.

Through the running app, driven by UI Automation: the page opens from the toolbar, a proofread
endpoint and key were typed and saved, `settings.json` came back with
`"apiKey": "dpapi:AQAAANCMnd8BFdER..."` — no plaintext — and reopening the page showed all
four values restored, the key masked. The `自动识别` dialog then opened with its endpoint
already filled from the same file.
