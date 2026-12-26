using System.Net;
using System.Text;
using System.Text.Json;

namespace Logos.Core;

// client for the brain's command endpoints (docs/shell-contract.md).
public sealed class BrainClient
{
    private readonly HttpClient _http;
    public string BaseUrl { get; set; }

    public BrainClient(string baseUrl)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        _http = new HttpClient(CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) };
    }

    // the brain is loopback-only by contract, so a proxy is never wanted.
    // explicit handler also keeps the default handler's proxy
    // auto-detection (native winhttp path) out of the connect entirely:
    // on oz's lenovo that path died with an unhandled
    // AccessViolationException inside ConnectToTcpHostAsync on the first
    // health check, brain up or down (2026-12-25).
    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    };

    public sealed record Status(bool Reachable, string State, bool AsrReady, string Detail);
    // Pipeline/Insert ride the brain's pipeline definition:
    // overlay-sink pipelines return Insert=false and the
    // module renders instead of inserting.
    public sealed record StopResult(bool Ok, string Text, string RawText, string TakeId, long DecodeMs, string Error, string ErrorCode = "", string Pipeline = "dictation", bool Insert = true, string[] Segments = null, string ReplaceText = "");

    public async Task<Status> GetStatusAsync()
    {
        try
        {
            using var resp = await _http.GetAsync(BaseUrl + "/status");
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return new Status(false, "", false, "brain answered " + (int)resp.StatusCode);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return new Status(
                true,
                GetString(root, "state"),
                root.TryGetProperty("asr_ready", out var ready) && ready.ValueKind == JsonValueKind.True,
                GetString(root, "asr"));
        }
        catch (Exception ex)
        {
            return new Status(false, "", false, ex.Message);
        }
    }

    public sealed record StartResult(bool Ok, string Error);

    public async Task<StartResult> StartAsync(string mode, string targetApp, string pipeline = "dictation")
    {
        try
        {
            var json = JsonSerializer.Serialize(new { mode, target_app = targetApp ?? "", pipeline });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(BaseUrl + "/commands/" + pipeline + ".start", content);
            if (resp.IsSuccessStatusCode)
                return new StartResult(true, "");
            var body = await resp.Content.ReadAsStringAsync();
            var error = body;
            try
            {
                using var doc = JsonDocument.Parse(body);
                error = GetString(doc.RootElement, "error");
                if (error.Length == 0) error = body;
            }
            catch { }
            return new StartResult(false,
                pipeline + " unavailable: " + error);
        }
        catch (Exception ex)
        {
            return new StartResult(false,
                pipeline + ".start failed: " + ex.Message);
        }
    }

    public async Task<StopResult> StopAsync(byte[] wav, string pipeline = "dictation", bool finalReplace = false)
    {
        try
        {
            using var content = new ByteArrayContent(wav);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            using var resp = await _http.PostAsync(BaseUrl + "/commands/" + pipeline + ".stop" + (finalReplace ? "?final_replace=1" : ""), content);
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (resp.StatusCode == HttpStatusCode.BadGateway
                || resp.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                // asr down (502) or empty take (422, code empty_take):
                // audio kept in the take record either way.
                return new StopResult(false, "", "", GetString(root, "take_id"), 0,
                    GetString(root, "error"), GetString(root, "code"));
            }
            if (!resp.IsSuccessStatusCode)
                return new StopResult(false, "", "", GetString(root, "take_id"), 0,
                    "brain answered " + (int)resp.StatusCode + ": " + body,
                    GetString(root, "code"));
            return new StopResult(
                true,
                GetString(root, "text"),
                GetString(root, "raw_text"),
                GetString(root, "take_id"),
                root.TryGetProperty("decode_ms", out var ms) && ms.TryGetInt64(out var v) ? v : 0,
                "",
                "",
                GetString(root, "pipeline") is { Length: > 0 } pl ? pl : pipeline,
                !root.TryGetProperty("insert", out var ins)
                    || ins.ValueKind != JsonValueKind.False,
                GetStringArray(root, "segments"),
                GetString(root, "replace_text"));
        }
        catch (Exception ex)
        {
            return new StopResult(false, "", "", "", 0, ex.Message);
        }
    }

    // chunked stop: brain streams ndjson segment lines;
    // onSegment fires in order as each lands (insertion
    // order is stream order), done line closes. segment
    // text carries trailing space except the last.
    public async Task<StopResult> StopChunkedAsync(
        byte[] wav, Func<string, Task> onSegment, string pipeline = "dictation")
    {
        try
        {
            using var content = new ByteArrayContent(wav);
            content.Headers.ContentType =
                new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                BaseUrl + "/commands/" + pipeline + ".stop?chunked=1")
                { Content = content };
            using var resp = await _http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync();
                return new StopResult(false, "", "", "", 0,
                    "brain answered " + (int)resp.StatusCode + ": " + body);
            }
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var reader = new System.IO.StreamReader(stream);
            string line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (line.Length == 0) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var type = GetString(root, "type");
                if (type == "segment")
                {
                    var text = GetString(root, "text");
                    if (text.Length > 0) await onSegment(text);
                }
                else if (type == "done")
                {
                    return new StopResult(true,
                        GetString(root, "text"),
                        GetString(root, "raw_text"),
                        GetString(root, "take_id"),
                        root.TryGetProperty("decode_ms", out var ms)
                            && ms.TryGetInt64(out var v) ? v : 0,
                        "");
                }
                else if (type == "error")
                {
                    return new StopResult(false,
                        GetString(root, "text"), "",
                        GetString(root, "take_id"), 0,
                        GetString(root, "error"));
                }
            }
            return new StopResult(false, "", "", "", 0,
                "chunked stream ended without done line");
        }
        catch (Exception ex)
        {
            return new StopResult(false, "", "", "", 0, ex.Message);
        }
    }

    public sealed record ControlResult(bool Ok, string Error);

    // brain control message (oz 2026-12-26): load /
    // unload / enable / disable a pipeline's model at
    // runtime, no brain restart. model_dir set in
    // settings -> load; cleared -> unload.
    public async Task<ControlResult> ControlAsync(
        string action, string pipeline,
        string modelDir = "", string python = "")
    {
        try
        {
            var json = JsonSerializer.Serialize(new
            {
                action,
                pipeline,
                model_dir = modelDir ?? "",
                python = python ?? "",
            });
            using var content = new StringContent(
                json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(
                BaseUrl + "/control", content);
            if (resp.IsSuccessStatusCode)
                return new ControlResult(true, "");
            var body = await resp.Content.ReadAsStringAsync();
            var error = body;
            try
            {
                using var doc = JsonDocument.Parse(body);
                error = GetString(doc.RootElement, "error");
                if (error.Length == 0) error = body;
            }
            catch { }
            return new ControlResult(false,
                "control " + action + " " + pipeline +
                " failed: " + error);
        }
        catch (Exception ex)
        {
            return new ControlResult(false,
                "control " + action + " " + pipeline +
                " failed: " + ex.Message);
        }
    }

    public async Task CancelAsync(string pipeline = "dictation")
    {
        try
        {
            using var content = new StringContent("", Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(BaseUrl + "/commands/" + pipeline + ".cancel", content);
        }
        catch
        {
            // cancel is best-effort; the take also dies with the brain's state
        }
    }

    public async Task<string> PreviewAsync(byte[] wavWindow, string pipeline = "dictation")
    {
        try
        {
            using var content = new ByteArrayContent(wavWindow);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            using var resp = await _http.PostAsync(BaseUrl + "/commands/" + pipeline + ".preview", content);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return GetString(doc.RootElement, "text");
        }
        catch
        {
            return null;
        }
    }

    public sealed record FeedResult(bool Ok, string Partial, string[] Segments, string Text, string Error);

    // streaming feed: new-audio wav chunk in, live partial
    // + endpoint-closed formatted segments out.
    public async Task<FeedResult> FeedAsync(byte[] wavChunk, string pipeline = "streaming")
    {
        try
        {
            using var content = new ByteArrayContent(wavChunk);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            using var resp = await _http.PostAsync(BaseUrl + "/commands/" + pipeline + ".feed", content);
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!resp.IsSuccessStatusCode)
                return new FeedResult(false, "", Array.Empty<string>(), "",
                    GetString(root, "error") is { Length: > 0 } e ? e : body);
            return new FeedResult(true, GetString(root, "partial"),
                GetStringArray(root, "segments"), GetString(root, "text"), "");
        }
        catch (Exception ex)
        {
            return new FeedResult(false, "", Array.Empty<string>(), "", ex.Message);
        }
    }

    private static string[] GetStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el)
            || el.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new System.Collections.Generic.List<string>();
        foreach (var item in el.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String)
                list.Add(item.GetString());
        return list.ToArray();
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : "";
}

public sealed class ShellSettings
{
    public string BrainUrl { get; set; } = "http://127.0.0.1:47841";
    public int MaxTakeSeconds { get; set; } = 300;
    public bool OverlayEnabled { get; set; } = true;
    // chunked final decode (oz 2026-12-26): silence-split
    // segments insert as they land. default off until oz
    // eyeballs the seams.
    public bool ChunkedDecode { get; set; } = false;
    // streaming final replace (oz 2026-12-26): after a
    // streaming take, swap the streamed insertion for
    // parakeet's full-take decode. default off: backspace
    // replacement in a live document is opt-in.
    public bool StreamingFinalReplace { get; set; } = false;
    public string ModelDir { get; set; } = "";   // parakeet dir; control-loaded live
    public string PhonemeModelDir { get; set; } = "";
    public string StreamingModelDir { get; set; } = "";
    public string Python { get; set; } = "python";

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    public static ShellSettings FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ShellSettings>(json) ?? new ShellSettings();
        }
        catch
        {
            return new ShellSettings();
        }
    }
}
