using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Tra tông và góp tông vào kho hongdangstudio.com (GET/POST /api/tong-bai), và đối chiếu kết quả máy dò
/// với tông ghi trên tiêu đề video, tông trên web. Chuyển từ bộ mã C++ của Hồng Đăng Studio (tra_tong.cpp, tu_dong.cpp).
/// </summary>
public static class TongApi
{
    public const string Endpoint = "https://hongdangstudio.com/api/tong-bai";
    public const string AppName = "Trình duyệt HD";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"HDBrowser/{App.VersionText}");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    public sealed class Lookup
    {
        public bool Ok, Found, Verified;
        public string Key = "", KeyMale = "", KeyFemale = "", Title = "", Artist = "", SourceName = "", Message = "", Error = "";
        public int Bpm;
    }

    public sealed class Submit
    {
        public bool Ok;
        public string Status = "", Voice = "", Key = "", Message = "", Error = "";
    }

    static string Str(JsonNode? o, string k)
    {
        try { return o?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : ""; } catch { return ""; }
    }

    static bool Bool(JsonNode? o, string k)
    {
        try { return o?[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b; } catch { return false; }
    }

    static double Num(JsonNode? o, string k)
    {
        try { return o?[k] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0; } catch { return 0; }
    }

    static string FoldTitle(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in YouTubeTitle.Fold(s.Normalize(NormalizationForm.FormC)))
            if (char.IsAsciiLetterOrDigit(c))
                sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Tiêu đề kho trả về có đúng là bài đang hỏi không (tránh kho khớp mờ sang bài khác).</summary>
    public static bool TitleMatches(string asked, string got)
    {
        var a = FoldTitle(asked);
        var b = FoldTitle(got);
        if (a.Length == 0 || b.Length == 0)
            return true;
        if (a == b)
            return true;
        var (sh, lo) = a.Length <= b.Length ? (a, b) : (b, a);
        return lo.Contains(sh, StringComparison.Ordinal) && sh.Length >= (int)(lo.Length * 0.65);
    }

    public static async Task<Lookup> LookupAsync(string title, string artist, string youtubeUrl, string voice, CancellationToken ct = default)
    {
        var r = new Lookup();
        if (title.Length < 2 && youtubeUrl.Length == 0) { r.Error = "Thiếu tên bài."; return r; }
        var url = Endpoint + "?ten=" + Uri.EscapeDataString(title);
        if (artist.Length > 0) url += "&casi=" + Uri.EscapeDataString(artist);
        if (youtubeUrl.Length > 0) url += "&yt=" + Uri.EscapeDataString(youtubeUrl);
        if (voice is "nam" or "nu") url += "&giong=" + voice;
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            var body = await ReadLimitedAsync(resp, ct);
            var o = JsonNode.Parse(body);
            r.Ok = Bool(o, "ok");
            r.Found = Bool(o, "found");
            r.Title = Str(o, "title");
            r.Artist = Str(o, "artist");
            r.Key = KeyDetector.NormalizeKey(Str(o, "key"));
            r.KeyMale = KeyDetector.NormalizeKey(Str(o, "keyMale"));
            r.KeyFemale = KeyDetector.NormalizeKey(Str(o, "keyFemale"));
            r.Bpm = (int)Math.Round(Num(o, "bpm"));
            r.SourceName = Str(o, "sourceName");
            r.Verified = Bool(o, "verified");
            r.Message = Str(o, "message");
            if (r.Found && title.Length > 0 && !TitleMatches(title, r.Title))
            {
                r.Found = false;
                r.Message = "Kho chỉ có bài gần giống, không phải bài này.";
            }
            // Kho có bài chỉ ghi một tông (tông nam hoặc tông nữ) mà không có trường "key" chung.
            if (r.Found && r.Key.Length == 0)
                r.Key = voice == "nu" && r.KeyFemale.Length > 0 ? r.KeyFemale
                    : voice == "nam" && r.KeyMale.Length > 0 ? r.KeyMale
                    : r.KeyFemale.Length > 0 ? r.KeyFemale
                    : r.KeyMale;
            if (r.Found && r.Key.Length == 0) r.Found = false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            r.Error = ex is TaskCanceledException ? "Hết thời gian chờ máy chủ." : ex.Message;
        }
        return r;
    }

    public static async Task<Submit> SubmitAsync(string title, string artist, string key, double bpm, double confidence, string voice)
    {
        var r = new Submit();
        if (title.Length < 2 || key.Length == 0) { r.Error = "Thiếu tên bài hoặc tông."; return r; }
        var o = new JsonObject { ["ten"] = Cut(title, 150), ["casi"] = Cut(artist, 150), ["tong"] = key };
        if (voice is "nam" or "nu" or "goc") o["giong"] = voice;
        if (bpm >= 30 && bpm <= 300) o["bpm"] = Math.Round(bpm, 1);
        if (confidence >= 0 && confidence <= 1) o["doTinCay"] = Math.Round(confidence, 2);
        o["app"] = AppName;
        try
        {
            using var content = new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(Endpoint, content);
            var res = JsonNode.Parse(await ReadLimitedAsync(resp, default));
            r.Ok = Bool(res, "ok");
            r.Status = Str(res, "status");
            r.Voice = Str(res, "giong");
            r.Key = Str(res, "key");
            r.Message = Str(res, "message");
        }
        catch (Exception ex)
        {
            r.Error = ex is TaskCanceledException ? "Hết thời gian chờ máy chủ." : ex.Message;
        }
        return r;
    }

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    static async Task<string> ReadLimitedAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        const int max = 256 * 1024;
        await using var st = await resp.Content.ReadAsStreamAsync(ct);
        var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await st.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + n > max) throw new InvalidDataException("Phản hồi quá lớn.");
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

/// <summary>
/// Nghe tiếng của chính video đang phát trong tab (captureStream + Web Audio, chỉ trong bộ nhớ, không tải gì từ YouTube),
/// lấy dần mẫu âm thanh về để dò tông.
/// </summary>
public sealed class TabAudioTap(CoreWebView2 core)
{
    const string StartScript = """
        (() => {
          try { if (window.__hdTong) window.__hdTong.stop(); } catch (e) {}
          const v = document.querySelector('#movie_player video, .html5-video-player video') || document.querySelector('video');
          if (!v) return JSON.stringify({ ok: false, err: 'novideo' });
          if (typeof v.captureStream !== 'function') return JSON.stringify({ ok: false, err: 'nocapture' });
          let stream;
          try { stream = v.captureStream(); } catch (e) { return JSON.stringify({ ok: false, err: String(e) }); }
          const ctx = new AudioContext();
          const st = { chunks: [], n: 0, max: ctx.sampleRate * 30, src: null, proc: null };
          const isAd = () => !!document.querySelector('.html5-video-player.ad-showing, .html5-video-player.ad-interrupting');
          const attach = () => {
            if (st.src || !stream.getAudioTracks().length) return;
            st.src = ctx.createMediaStreamSource(stream);
            st.proc = ctx.createScriptProcessor(4096, 2, 1);
            st.proc.onaudioprocess = e => {
              if (v.paused || isAd() || st.n >= st.max) return;
              const ib = e.inputBuffer, n = ib.length;
              const a = ib.getChannelData(0), b = ib.numberOfChannels > 1 ? ib.getChannelData(1) : a;
              const m = new Int16Array(n);
              for (let i = 0; i < n; i++) { let s = (a[i] + b[i]) * 0.5; m[i] = (s < -1 ? -1 : s > 1 ? 1 : s) * 32767; }
              st.chunks.push(m); st.n += n;
            };
            st.src.connect(st.proc); st.proc.connect(ctx.destination);
          };
          attach();
          stream.addEventListener('addtrack', attach);
          st.take = () => {
            if (!st.n) return '';
            const all = new Int16Array(st.n); let o = 0;
            for (const c of st.chunks) { all.set(c, o); o += c.length; }
            st.chunks = []; st.n = 0;
            const u8 = new Uint8Array(all.buffer); let s = '';
            for (let i = 0; i < u8.length; i += 0x8000) s += String.fromCharCode.apply(null, u8.subarray(i, i + 0x8000));
            return btoa(s);
          };
          st.stop = () => {
            try { st.proc && st.proc.disconnect(); st.src && st.src.disconnect(); } catch (e) {}
            try { stream.getTracks().forEach(t => t.stop()); } catch (e) {}
            try { ctx.close(); } catch (e) {}
            if (window.__hdTong === st) delete window.__hdTong;
          };
          st.sr = ctx.sampleRate;
          window.__hdTong = st;
          return ctx.resume().then(() => JSON.stringify({ ok: ctx.state === 'running', sr: ctx.sampleRate, err: ctx.state }));
        })()
        """;

    public int SampleRate { get; private set; }

    static string? CdpValue(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("exceptionDetails", out _))
            return null;
        return doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
    }

    /// <summary>Bắt đầu nghe. Trả "" khi được, không thì lý do (tiếng Việt).</summary>
    public async Task<string> StartAsync()
    {
        string? raw = null;
        try
        {
            // userGesture: cho phép Web Audio chạy như khi người dùng bấm trên trang.
            var args = new JsonObject { ["expression"] = StartScript, ["userGesture"] = true, ["awaitPromise"] = true, ["returnByValue"] = true };
            raw = CdpValue(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args.ToJsonString()));
        }
        catch
        {
        }
        if (raw == null)
        {
            try
            {
                var r = await core.ExecuteScriptAsync(StartScript);
                raw = JsonSerializer.Deserialize<string>(r);
            }
            catch
            {
            }
        }
        if (raw == null)
            return "Không nghe được tiếng của trang này.";
        try
        {
            var o = JsonNode.Parse(raw);
            if (o?["ok"]?.GetValue<bool>() == true)
            {
                SampleRate = (int)(o["sr"]?.GetValue<double>() ?? 0);
                return SampleRate >= 8000 ? "" : "Không nghe được tiếng của trang này.";
            }
            return (o?["err"]?.GetValue<string>()) switch
            {
                "novideo" => "Chưa thấy video đang phát trên trang.",
                "suspended" => "Trình duyệt chưa cho phát âm thanh. Hãy bấm vào video một lần rồi dò lại.",
                _ => "Không nghe được tiếng của video này.",
            };
        }
        catch
        {
            return "Không nghe được tiếng của trang này.";
        }
    }

    /// <summary>Lấy các mẫu mới (mono, -1..1) từ lần lấy trước.</summary>
    public async Task<float[]> TakeAsync()
    {
        try
        {
            var r = await core.ExecuteScriptAsync("window.__hdTong ? window.__hdTong.take() : null");
            var b64 = JsonSerializer.Deserialize<string?>(r);
            if (string.IsNullOrEmpty(b64))
                return [];
            var bytes = Convert.FromBase64String(b64);
            var n = bytes.Length / 2;
            var f = new float[n];
            for (int i = 0; i < n; i++)
                f[i] = (short)(bytes[2 * i] | (bytes[2 * i + 1] << 8)) / 32768f;
            return f;
        }
        catch
        {
            return [];
        }
    }

    public async Task StopAsync()
    {
        try { await core.ExecuteScriptAsync("window.__hdTong ? (window.__hdTong.stop(), 1) : 0"); } catch { }
    }
}
