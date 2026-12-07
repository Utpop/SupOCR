using System.Text.Json.Nodes;
using SupOCR.Application;
using SupOCR.Domain;

namespace SupOCR.Mcp;

/// <summary>
/// MCP tool surface for SUP to SRT work.
///
/// This class owns nothing but transport concerns: schema, argument validation and error
/// mapping. Every decision about tasks, pages, leasing, merging or export lives in
/// <see cref="TaskService"/>, which the desktop app calls too.
/// </summary>
public sealed class SupServer
{
    private const string Version = "1.0.0";

    private readonly TaskService _service;

    public SupServer(TaskService service) => _service = service;

    public JsonObject Initialize(JsonNode? id) => JsonRpcChannel.Result(id, new JsonObject
    {
        ["protocolVersion"] = "2026-07-28",
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject { ["name"] = "supocr", ["version"] = Version },
        ["instructions"] =
            "You are OCR-ing image subtitles that were originally SUP/PGS pictures. " +
            "You have vision: each page returned by supocr_get_page is a real image you can see. " +
            "Do not look for another OCR tool and do not call one. " +
            "Every text row on a page starts with a label like #007 in the left column. " +
            "Transcribe faithfully in the source language. Keep punctuation and line breaks. " +
            "Do not translate, do not polish, and do not add words that are not in the picture. " +
            "When a character cannot be confirmed, keep your best reading and list it as uncertain. " +
            "Return one entry per label, each carrying that label. " +
            "If a label is unreadable, omit it instead of inventing text.",
    });

    public JsonObject ListTools(JsonNode? id) => JsonRpcChannel.Result(id, new JsonObject
    {
        ["tools"] = Nodes(
            Tool("supocr_inspect_sup",
                "Parse a SUP/PGS file and report event and page statistics without creating a task.",
                Schema(("path", "string", "Absolute path to the .sup file", true),
                       ("maxEvents", "integer", "Optional cap on parsed events", false))),

            Tool("supocr_create_task",
                "Parse a SUP/PGS file, split subtitle regions, merge fade frames and compose labelled OCR pages.",
                Schema(("path", "string", "Absolute path to the .sup file", true),
                       ("taskId", "string", "Optional explicit task id", false))),

            Tool("supocr_list_tasks",
                "List tasks with page and review progress.",
                Schema()),

            Tool("supocr_get_page",
                "Return ONE composed page image plus its label to EventId table. " +
                "Omit pageNumber to lease the next pending page.",
                Schema(("taskId", "string", "Task id", true),
                       ("pageNumber", "integer", "Explicit page number", false),
                       ("leaseSeconds", "integer", "Reservation lifetime, default 600", false))),

            Tool("supocr_submit_ocr",
                "Store OCR text for one page. Unknown labels are rejected, not guessed.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["taskId"] = Prop("string", "Task id"),
                        ["pageNumber"] = Prop("integer", "Page the results came from"),
                        ["results"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "One object per label: { label, text, uncertain? }",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["label"] = Prop("string", "Label from the page, e.g. #007"),
                                    ["text"] = Prop("string", "Transcribed text; \\n for a line break"),
                                    ["uncertain"] = Prop("string", "Unconfirmed characters"),
                                },
                                ["required"] = new JsonArray("label", "text"),
                            },
                        },
                        ["engineName"] = Prop("string", "Default dsh-agent"),
                        ["modelName"] = Prop("string", "Model label"),
                    },
                    ["required"] = new JsonArray("taskId", "pageNumber", "results"),
                }),

            Tool("supocr_get_review_items",
                "Return review rows joined from OCR, AI suggestions and manual decisions.",
                Schema(("taskId", "string", "Task id", true),
                       ("filter", "string", "all | pending | suggested | uncertain | failed | confirmed", false),
                       ("offset", "integer", "Row offset, default 0", false),
                       ("limit", "integer", "Page size, default 50", false))),

            Tool("supocr_submit_proofreading",
                "Store an AI proofreading proposal for one event. " +
                "A proposal never overwrites OCR text or a human decision.",
                Schema(("taskId", "string", "Task id", true),
                       ("eventId", "string", "Event id", true),
                       ("proposedText", "string", "Corrected text; identical text means no change", true),
                       ("changeReason", "string", "Why the text changed", false),
                       ("evidenceType", "string", "VisualReview or TextOnlyReview", false),
                       ("engineName", "string", "Engine label", false),
                       ("modelName", "string", "Model label", false))),

            Tool("supocr_update_subtitle",
                "Record a review decision for one event: accept, reject, edit or reset.",
                Schema(("taskId", "string", "Task id", true),
                       ("eventId", "string", "Event id", true),
                       ("decision", "string", "accept | reject | edit | reset", true),
                       ("text", "string", "Replacement text, required for edit", false))),

            Tool("supocr_get_status",
                "Task progress: pages, OCR coverage and review counts.",
                Schema(("taskId", "string", "Task id", true))),

            Tool("supocr_run_direct_api",
                "Run the direct OCR API over pending pages instead of waiting for an agent. " +
                "Needs an endpoint and model; without them the call is refused rather than " +
                "silently doing nothing.",
                Schema(("taskId", "string", "Task id", true),
                       ("endpoint", "string", "Chat completions URL", false),
                       ("model", "string", "Model name", false),
                       ("apiKey", "string", "Bearer token", false),
                       ("limitPages", "integer", "Stop after this many pages", false),
                       ("concurrency", "integer", "Pages in flight, default 2", false))),

            Tool("supocr_export_srt",
                "Write an SRT from confirmed text and original timestamps.",
                Schema(("taskId", "string", "Task id", true),
                       ("outputPath", "string", "Explicit .srt path", false),
                       ("preview", "boolean", "Return the SRT text instead of writing", false)))
        )
    });

    private static JsonArray Nodes(params JsonObject[] items) => new(items.Select(i => (JsonNode)i).ToArray());

    private static JsonObject Tool(string name, string description, JsonObject schema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = schema,
    };

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description,
    };

    private static JsonObject Schema(params (string Name, string Type, string Description, bool Required)[] fields)
    {
        var props = new JsonObject();
        var required = new JsonArray();

        foreach (var (name, type, description, isRequired) in fields)
        {
            props[name] = Prop(type, description);
            if (isRequired) required.Add(name);
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = props };
        if (required.Count > 0) schema["required"] = required;
        return schema;
    }

    public JsonObject CallTool(JsonNode? id, string name, JsonObject args)
    {
        try
        {
            return name switch
            {
                "supocr_inspect_sup" => Inspect(args),
                "supocr_create_task" => CreateTask(args),
                "supocr_list_tasks" => ListTasks(),
                "supocr_get_page" => GetPage(args),
                "supocr_submit_ocr" => SubmitOcr(args),
                "supocr_get_review_items" => GetReviewItems(args),
                "supocr_submit_proofreading" => SubmitProofreading(args),
                "supocr_update_subtitle" => UpdateSubtitle(args),
                "supocr_get_status" => GetStatus(args),
                "supocr_run_direct_api" => RunDirectApi(id, args),
                "supocr_export_srt" => ExportSrt(args),
                _ => JsonRpcChannel.Error(id, -32601, $"unknown tool: {name}"),
            };
        }
        catch (FileNotFoundException ex)
        {
            return JsonRpcChannel.Error(id, -32001, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return JsonRpcChannel.Error(id, -32002, ex.Message);
        }
        catch (Exception ex)
        {
            return JsonRpcChannel.Error(id, -32603, ex.Message);
        }
    }

    private static JsonObject Text(string text) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
    };

    private static JsonObject Text(JsonObject payload) => Text(payload.ToJsonString());

    private static JsonObject Text(JsonArray payload) => Text(payload.ToJsonString());

    private JsonObject Inspect(JsonObject args)
    {
        var path = RequirePath(args, "path");
        var doc = new SupOCR.Pgs.PgsDecoder().DecodeFile(path, ArgInt(args, "maxEvents", int.MaxValue));

        return Text(new JsonObject
        {
            ["file"] = Path.GetFileName(path),
            ["segments"] = doc.SegmentCount,
            ["displaySets"] = doc.DisplaySets.Count,
            ["events"] = doc.Events.Count,
            ["videoWidth"] = doc.VideoWidth,
            ["videoHeight"] = doc.VideoHeight,
            ["frameRate"] = doc.FrameRate,
            ["durationSeconds"] = Math.Round((doc.LastPts - doc.FirstPts) / 90000.0, 2),
            ["warnings"] = doc.Warnings.Count,
        });
    }

    private JsonObject CreateTask(JsonObject args)
    {
        var path = RequirePath(args, "path");
        var taskId = ArgString(args, "taskId");

        var result = _service.CreateTask(path, taskId);

        return Text(new JsonObject
        {
            ["taskId"] = result.TaskId,
            ["rawEvents"] = result.RawEvents,
            ["mergedEvents"] = result.MergedEvents,
            ["mergedFrames"] = result.MergedFrames,
            ["regions"] = result.Regions,
            ["pages"] = result.Pages,
            ["warnings"] = result.Warnings,
        });
    }

    private JsonObject ListTasks()
    {
        var rows = new JsonArray();
        foreach (var task in _service.ListTasks())
        {
            var summary = ReviewSummariser.Summarise(_service.BuildReviewItems(task));
            rows.Add(new JsonObject
            {
                ["taskId"] = task.TaskId,
                ["source"] = Path.GetFileName(task.SourcePath),
                ["events"] = task.Events.Count,
                ["pages"] = task.Pages.Count,
                ["pendingPages"] = task.PendingPages,
                ["ocrDone"] = task.Ocr.Count,
                ["confirmed"] = summary.Confirmed,
                ["createdAt"] = task.CreatedAt.ToString("O"),
            });
        }
        return Text(rows);
    }

    private JsonObject GetPage(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var lease = TimeSpan.FromSeconds(ArgInt(args, "leaseSeconds", 600));

        var task = _service.GetTask(taskId);
        PageRecord page;
        IReadOnlyDictionary<string, string> labels;

        if (args["pageNumber"] is not null)
        {
            page = _service.GetPage(taskId, ArgInt(args, "pageNumber", 0));
            labels = page.Slots.ToDictionary(s => s.Label, s => s.EventId);
        }
        else
        {
            var handout = _service.LeaseNextPage(taskId, "dsh-agent", lease);
            if (handout is null)
            {
                return Text(new JsonObject
                {
                    ["done"] = true,
                    ["taskId"] = taskId,
                    ["pages"] = task.Pages.Count,
                    ["submitted"] = task.SubmittedPages,
                });
            }
            page = handout.Page;
            labels = handout.Labels;
        }

        var full = _service.GetPageImagePath(task, page);
        if (!File.Exists(full)) throw new FileNotFoundException($"page image missing: {full}");

        var labelMap = new JsonObject();
        foreach (var kv in labels) labelMap[kv.Key] = kv.Value;

        var meta = new JsonObject
        {
            ["taskId"] = taskId,
            ["pageNumber"] = page.PageNumber,
            ["totalPages"] = task.Pages.Count,
            ["width"] = page.Width,
            ["height"] = page.Height,
            ["labels"] = labelMap,
            ["format"] = "<label>|<text>, one line per slot; use \\n inside a subtitle",
        };

        return new JsonObject
        {
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = meta.ToJsonString() },
                new JsonObject
                {
                    ["type"] = "image",
                    ["data"] = Convert.ToBase64String(File.ReadAllBytes(full)),
                    ["mimeType"] = "image/png",
                }),
        };
    }

    private JsonObject SubmitOcr(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var pageNumber = ArgInt(args, "pageNumber", 0);
        var engine = ArgString(args, "engineName") ?? "dsh-agent";
        var model = ArgString(args, "modelName");

        if (args["results"] is not JsonArray results)
            throw new InvalidOperationException("results must be an array");

        var rows = new List<(string, string, string?)>();
        foreach (var node in results)
        {
            if (node is not JsonObject row) continue;
            var label = row["label"]?.GetValue<string>() ?? string.Empty;
            var text = row["text"]?.GetValue<string>() ?? string.Empty;
            var uncertain = row["uncertain"]?.GetValue<string>();
            rows.Add((label, text, uncertain));
        }

        var outcome = _service.SubmitPageOcr(taskId, pageNumber, rows, engine, model);

        return Text(new JsonObject
        {
            ["taskId"] = taskId,
            ["pageNumber"] = outcome.PageNumber,
            ["accepted"] = outcome.Accepted,
            ["rejectedLabels"] = new JsonArray(outcome.Rejected.Select(r => (JsonNode)r!).ToArray()),
            ["aliasFilled"] = outcome.AliasesFilled,
            ["remainingPages"] = outcome.RemainingPages,
        });
    }

    private JsonObject GetReviewItems(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var filter = ArgString(args, "filter") ?? "all";
        int offset = ArgInt(args, "offset", 0);
        int limit = ArgInt(args, "limit", 50);

        var items = _service.BuildReviewItems(_service.GetTask(taskId));

        IEnumerable<ReviewItem> filtered = filter switch
        {
            "pending" => items.Where(i => !i.IsConfirmed),
            "suggested" => items.Where(i => i.ProposedText.Length > 0),
            "uncertain" => items.Where(i => i.State == ReviewState.OcrUncertain),
            "failed" => items.Where(i => i.State == ReviewState.OcrFailed),
            "confirmed" => items.Where(i => i.IsConfirmed),
            _ => items,
        };

        var selected = filtered.Skip(offset).Take(limit).Select(i => new JsonObject
        {
            ["eventId"] = i.EventId,
            ["start"] = Math.Round(i.StartPts / 90000.0, 3),
            ["end"] = Math.Round(i.EndPts / 90000.0, 3),
            ["ocrText"] = i.OcrText,
            ["proposedText"] = i.ProposedText,
            ["finalText"] = i.FinalText,
            ["state"] = i.State.ToString(),
            ["changeReason"] = i.ChangeReason,
            ["uncertain"] = i.UncertainCharacters,
            ["evidenceType"] = i.EvidenceType,
        }).ToList();

        var summary = ReviewSummariser.Summarise(items);

        return Text(new JsonObject
        {
            ["total"] = summary.Total,
            ["returned"] = selected.Count,
            ["offset"] = offset,
            ["confirmed"] = summary.Confirmed,
            ["pending"] = summary.Pending,
            ["summary"] = new JsonObject
            {
                ["ocrFailed"] = summary.OcrFailed,
                ["ocrUncertain"] = summary.OcrUncertain,
                ["withSuggestion"] = summary.WithSuggestion,
                ["missingText"] = summary.MissingText,
            },
            ["items"] = new JsonArray(selected.ToArray()),
        });
    }

    private JsonObject SubmitProofreading(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var eventId = RequireString(args, "eventId");
        var proposed = RequireString(args, "proposedText");

        _service.StoreSuggestion(taskId, new SuggestionRecord
        {
            EventId = eventId,
            ProposedText = proposed,
            ChangeReason = ArgString(args, "changeReason"),
            EvidenceType = ArgString(args, "evidenceType") ?? "VisualReview",
            EngineName = ArgString(args, "engineName") ?? "dsh-agent",
            ModelName = ArgString(args, "modelName"),
        });

        return Text(new JsonObject { ["taskId"] = taskId, ["eventId"] = eventId, ["stored"] = true });
    }

    private JsonObject UpdateSubtitle(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var eventId = RequireString(args, "eventId");
        var decisionText = RequireString(args, "decision");

        var kind = decisionText.ToLowerInvariant() switch
        {
            "accept" => ReviewDecisionKind.Accept,
            "reject" => ReviewDecisionKind.Reject,
            "edit" => ReviewDecisionKind.Edit,
            "reset" => ReviewDecisionKind.Reset,
            _ => throw new InvalidOperationException($"unknown decision: {decisionText}"),
        };

        var text = ArgString(args, "text");
        if (kind == ReviewDecisionKind.Edit && text is null)
            throw new InvalidOperationException("edit requires text");

        _service.ApplyReviewDecision(taskId, eventId, new ReviewDecision(kind, text));

        return Text(new JsonObject { ["taskId"] = taskId, ["eventId"] = eventId, ["decision"] = kind.ToString() });
    }

    private JsonObject GetStatus(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var task = _service.GetTask(taskId);
        var summary = ReviewSummariser.Summarise(_service.BuildReviewItems(task));

        return Text(new JsonObject
        {
            ["taskId"] = taskId,
            ["source"] = Path.GetFileName(task.SourcePath),
            ["events"] = task.Events.Count,
            ["mergedFrames"] = task.MergedFrames,
            ["pages"] = task.Pages.Count,
            ["pendingPages"] = task.PendingPages,
            ["submittedPages"] = task.SubmittedPages,
            ["ocrResults"] = task.Ocr.Count,
            ["suggestions"] = task.Suggestions.Count,
            ["manualDecisions"] = task.Manual.Count,
            ["confirmed"] = summary.Confirmed,
            ["pending"] = summary.Pending,
            ["missingText"] = summary.MissingText,
            ["completion"] = Math.Round(summary.CompletionRatio, 4),
        });
    }

    private JsonObject RunDirectApi(JsonNode? id, JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        var endpoint = ArgString(args, "endpoint");
        var model = ArgString(args, "model");

        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model))
        {
            return JsonRpcChannel.Error(id, -32003,
                "direct API needs both endpoint and model; nothing was called");
        }

        var engine = new SupOCR.Ocr.OpenAiCompatibleOcrEngine(new SupOCR.Ocr.OcrEngineOptions
        {
            Endpoint = endpoint,
            Model = model,
            ApiKey = ArgString(args, "apiKey"),
        });

        var runner = new OcrRunner(_service, engine);
        var options = new OcrRunOptions
        {
            Concurrency = ArgInt(args, "concurrency", 2),
            LimitPages = args["limitPages"] is null ? null : ArgInt(args, "limitPages", 1),
        };

        var result = runner.RunAsync(taskId, options, null, CancellationToken.None)
            .GetAwaiter().GetResult();

        return Text(new JsonObject
        {
            ["taskId"] = taskId,
            ["pagesProcessed"] = result.PagesProcessed,
            ["eventsFilled"] = result.EventsFilled,
            ["eventsEmpty"] = result.EventsEmpty,
            ["pagesFailed"] = result.PagesFailed,
            ["failures"] = new JsonArray(result.Failures.Select(f => (JsonNode)f!).ToArray()),
        });
    }

    private JsonObject ExportSrt(JsonObject args)
    {
        var taskId = RequireString(args, "taskId");
        bool preview = args["preview"]?.GetValue<bool>() ?? false;

        if (preview)
        {
            return Text(new JsonObject { ["srt"] = _service.PreviewSrt(taskId) });
        }

        var outcome = _service.ExportSrt(taskId, ArgString(args, "outputPath"));

        return Text(new JsonObject
        {
            ["srt"] = outcome.Path,
            ["cues"] = outcome.Cues,
            ["skippedNoText"] = outcome.Skipped,
            ["unconfirmed"] = outcome.Unconfirmed,
            ["issues"] = outcome.Issues,
        });
    }

    private static string RequirePath(JsonObject args, string key)
    {
        var raw = RequireString(args, key);
        var full = Path.GetFullPath(raw);
        if (!File.Exists(full)) throw new FileNotFoundException($"not found: {full}");
        return full;
    }

    private static string RequireString(JsonObject args, string key)
        => args[key]?.GetValue<string>() ?? throw new InvalidOperationException($"missing argument: {key}");

    private static string? ArgString(JsonObject args, string key)
    {
        var node = args[key];
        if (node is null) return null;
        try { return node.GetValue<string>(); } catch { return null; }
    }

    private static int ArgInt(JsonObject args, string key, int fallback)
    {
        var node = args[key];
        if (node is null) return fallback;
        try { return node.GetValue<int>(); } catch { return fallback; }
    }
}
