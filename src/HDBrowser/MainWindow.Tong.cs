using System.Windows;

namespace HDBrowser;

/// <summary>
/// Nút Tông trên tab YouTube: đọc tông trên tiêu đề video; không có thì tra kho hongdangstudio.com;
/// vẫn không có thì nghe tiếng video đang phát để dò, và góp kết quả chắc chắn vào kho.
/// </summary>
public partial class MainWindow
{
    sealed class TongState
    {
        public string VideoKey = "";
        public string Key = "";
        public string Headline = "";
        public string Detail = "";
        public bool CanListen;
        public bool Listening;
        public double Progress;
        public CancellationTokenSource? Cts;
    }

    /// <summary>Kết quả theo video (trong phiên chạy), để bấm lại khỏi tra lại.</summary>
    static readonly Dictionary<string, TongState> TongCache = new();
    TongState? _tong;

    const double TongSendThreshold = 0.75;

    static string VideoKeyOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u))
            return url;
        var q = System.Web.HttpUtility.ParseQueryString(u.Query);
        var v = q["v"];
        return !string.IsNullOrEmpty(v) ? "v:" + v : u.AbsolutePath;
    }

    void UpdateTongButton(BrowserTab t)
    {
        var yt = !IsIncognito && YouTubeTitle.IsYouTubeWatch(t.Url);
        TongButton.Visibility = yt ? Visibility.Visible : Visibility.Collapsed;
        if (!yt)
        {
            if (TongPopup.IsOpen && _tong is { Listening: false })
                TongPopup.IsOpen = false;
            return;
        }
        var key = VideoKeyOf(t.Url);
        TongCache.TryGetValue(key, out var st);
        TongButtonText.Text = st == null ? "Tông" : st.Listening ? "Tông…" : st.Key.Length > 0 ? st.Key : "Tông";
        if (TongPopup.IsOpen && _tong != null && _tong.VideoKey != key && !_tong.Listening)
            TongPopup.IsOpen = false;
    }

    void ShowTong(TongState st)
    {
        if (_tong != st)
            return;
        TongKeyText.Text = st.Key.Length > 0 ? st.Key : st.Listening ? "…" : "–";
        TongHeadText.Text = st.Headline;
        TongDetailText.Text = st.Detail;
        TongDetailText.Visibility = st.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TongProgressBar.Visibility = st.Listening ? Visibility.Visible : Visibility.Collapsed;
        TongProgressBar.Value = st.Progress * 100;
        TongActionButton.Visibility = st.Listening || st.CanListen ? Visibility.Visible : Visibility.Collapsed;
        TongActionButton.Content = st.Listening ? "Dừng" : st.Key.Length > 0 ? "Nghe để dò lại" : "Nghe để dò";
        if (Active != null)
            UpdateTongButton(Active);
    }

    async void Tong_Click(object s, RoutedEventArgs e)
    {
        var tab = Active;
        if (tab?.Core == null || !YouTubeTitle.IsYouTubeWatch(tab.Url))
            return;
        var key = VideoKeyOf(tab.Url);
        if (!TongCache.TryGetValue(key, out var st))
        {
            st = new TongState { VideoKey = key };
            TongCache[key] = st;
            _tong = st;
            TongPopup.IsOpen = true;
            await RunTongLookupAsync(tab, st);
            return;
        }
        _tong = st;
        ShowTong(st);
        TongPopup.IsOpen = true;
    }

    async void TongAction_Click(object s, RoutedEventArgs e)
    {
        var st = _tong;
        if (st == null)
            return;
        if (st.Listening)
        {
            st.Cts?.Cancel();
            return;
        }
        var tab = Active;
        if (tab?.Core == null || VideoKeyOf(tab.Url) != st.VideoKey)
            return;
        var title = await VideoTitleAsync(tab);
        await ListenTongAsync(tab, st, TitleKeysFor(title), null, title);
    }

    static async Task<string> VideoTitleAsync(BrowserTab tab)
    {
        string title = "";
        try
        {
            var r = await tab.Core!.ExecuteScriptAsync(
                "(() => { const h = document.querySelector('ytd-watch-metadata h1, h1.ytd-watch-metadata, #title h1'); return h ? h.textContent.trim() : ''; })()");
            title = System.Text.Json.JsonSerializer.Deserialize<string>(r) ?? "";
        }
        catch
        {
        }
        if (string.IsNullOrWhiteSpace(title))
            title = YouTubeTitle.FromPageTitle(tab.Core?.DocumentTitle ?? tab.Title);
        return title.Trim();
    }

    static YouTubeTitle.TitleKeys TitleKeysFor(string title) => YouTubeTitle.ExtractKeys(title);

    static string YouTubeUrlOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            return url;
        if (u.AbsolutePath == "/watch")
        {
            var v = System.Web.HttpUtility.ParseQueryString(u.Query)["v"];
            if (!string.IsNullOrEmpty(v))
                return "https://www.youtube.com/watch?v=" + Uri.EscapeDataString(v);
        }
        return u.GetLeftPart(UriPartial.Path);
    }

    async Task RunTongLookupAsync(BrowserTab tab, TongState st)
    {
        st.Headline = "Đang đọc tiêu đề video…";
        ShowTong(st);
        var title = await VideoTitleAsync(tab);
        var td = TitleKeysFor(title);

        // 1. Tông ghi trên tiêu đề video.
        if (!td.Empty)
        {
            st.Key = td.Main;
            var voice = td.Key.Length > 0 ? "" : td.KeyFemale.Length > 0 && td.KeyMale.Length > 0
                ? $" (nữ {td.KeyFemale}, nam {td.KeyMale})" : td.KeyFemale.Length > 0 ? " (tone nữ)" : " (tone nam)";
            st.Headline = KeyDetector.ParseKey(st.Key, out var r, out var m) ? KeyDetector.KeyNameVi(r, m) + voice : voice;
            st.Detail = "Theo tông ghi trên tiêu đề video.";
            st.CanListen = true;
            ShowTong(st);
            return;
        }

        // 2. Tra kho hongdangstudio.com. Thử các cách tách tên bài / ca sĩ (kể cả tiêu đề "Ca sĩ - Bài").
        var songs = YouTubeTitle.ExtractSongs(title);
        var song = songs.Count > 0 ? songs[0] : new YouTubeTitle.SongName("", "");
        st.Headline = "Đang tra kho tông…";
        ShowTong(st);
        TongApi.Lookup? web = null;
        var ytUrl = YouTubeUrlOf(tab.Url);
        var share = TongShareAllowed();
        foreach (var cand in songs)
        {
            if (!share)
                break; // người dùng không cho gửi: chỉ nghe và dò trên máy
            if (cand.Title.Length < 2)
                continue;
            var r = await TongApi.LookupAsync(cand.Title, cand.Artist, ytUrl, "");
            if (r.Found)
            {
                web = r;
                song = cand;
                break;
            }
        }
        if (web != null)
        {
            st.Key = web.Key;
            st.Headline = KeyDetector.ParseKey(web.Key, out var r, out var m) ? KeyDetector.KeyNameVi(r, m) : web.Key;
            var parts = new List<string> { "Theo kho tông Hồng Đăng Studio" + (web.SourceName.Length > 0 ? $" ({web.SourceName})" : "") + "." };
            if (web.KeyMale.Length > 0 || web.KeyFemale.Length > 0)
                parts.Add($"Tông nam {Or(web.KeyMale)}, tông nữ {Or(web.KeyFemale)}.");
            if (web.Bpm > 0)
                parts.Add($"{web.Bpm} BPM.");
            if (!web.Verified)
                parts.Add("Kho chưa duyệt tông này.");
            st.Detail = string.Join(" ", parts);
            st.CanListen = true;
            ShowTong(st);
            return;
        }

        // 3. Nghe tiếng video để dò.
        await ListenTongAsync(tab, st, td, null, title, song);
    }

    static string Or(string s) => s.Length > 0 ? s : "chưa có";

    async Task ListenTongAsync(BrowserTab tab, TongState st, YouTubeTitle.TitleKeys td, TongApi.Lookup? web, string title, YouTubeTitle.SongName? song = null)
    {
        var core = tab.Core;
        if (core == null)
            return;
        song ??= YouTubeTitle.ExtractSong(title);
        var tap = new TabAudioTap(core);
        var err = await tap.StartAsync();
        if (err.Length > 0)
        {
            st.Headline = err;
            st.Detail = "";
            st.CanListen = true;
            ShowTong(st);
            return;
        }
        st.Cts = new CancellationTokenSource();
        st.Listening = true;
        st.Key = "";
        st.Progress = 0;
        st.Headline = "Đang nghe bài đang phát…";
        st.Detail = "Cứ để video phát (có thể tắt tiếng tab). Máy nghe 30 đến 75 giây rồi tự dừng.";
        ShowTong(st);

        var live = new LiveKeyDetector(tap.SampleRate);
        var silentSince = DateTime.UtcNow;
        double lastAudible = 0;
        var cancelled = false;
        string stopNote = "";
        try
        {
            while (true)
            {
                await Task.Delay(1000, st.Cts.Token);
                if (tab.Core == null || VideoKeyOf(tab.Url) != st.VideoKey)
                {
                    stopNote = "Trang đã chuyển sang video khác.";
                    break;
                }
                var samples = await tap.TakeAsync();
                if (samples.Length > 0)
                {
                    var fresh = await Task.Run(() => live.Add(samples));
                    if (fresh && live.Current.Ok)
                    {
                        st.Headline = $"Đang nghe… tạm thời {live.Current.Key} ({live.Current.Confidence:P0})";
                    }
                }
                st.Progress = Math.Min(1, live.AudibleSeconds / live.MaxSeconds);
                ShowTong(st);
                if (live.AudibleSeconds > lastAudible) { lastAudible = live.AudibleSeconds; silentSince = DateTime.UtcNow; }
                else if ((DateTime.UtcNow - silentSince).TotalSeconds > 20)
                {
                    stopNote = "Không nghe thấy tiếng. Hãy bật video (đang phát, không phải quảng cáo) rồi dò lại.";
                    break;
                }
                if (live.Stable || live.TimeUp)
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        await tap.StopAsync();
        st.Listening = false;
        st.Cts = null;
        if (cancelled)
        {
            st.Headline = "Đã dừng nghe.";
            st.Detail = "";
            st.CanListen = true;
            ShowTong(st);
            return;
        }

        var d = live.Stable ? live.Current : await Task.Run(live.DetectNow);
        if (!d.Ok && stopNote.Length > 0)
            d.Message = stopNote;
        var res = TongDecision.Decide(d, td, web);
        st.CanListen = true;
        if (!res.Ok)
        {
            st.Headline = res.Message.Length > 0 ? res.Message : "Chưa dò được tông.";
            st.Detail = "";
            ShowTong(st);
            return;
        }
        st.Key = res.Key;
        st.Headline = res.KeyVi;
        var detail = $"{res.Reason} Độ tin cậy {res.Confidence:P0}." + (res.Bpm > 0 ? $" Khoảng {res.Bpm:0} BPM." : "");
        st.Detail = detail;
        ShowTong(st);

        // Góp vào kho khi đủ chắc: máy đã nghe được bài, biết tên bài, kho chưa có tông đã duyệt.
        var voice = td.Key.Length == 0 && td.KeyFemale.Length > 0 && td.KeyMale.Length == 0 ? "nu"
            : td.Key.Length == 0 && td.KeyMale.Length > 0 && td.KeyFemale.Length == 0 ? "nam" : "";
        if (voice.Length == 0 && td.Key.Length == 0 && td.HasVoice)
            voice = KeyDetector.NormalizeKey(td.KeyFemale) == res.Key ? "nu" : KeyDetector.NormalizeKey(td.KeyMale) == res.Key ? "nam" : "";
        var storeHas = web is { Found: true, Verified: true } &&
                       (voice == "nu" ? web.KeyFemale.Length > 0 : voice != "nam" || web.KeyMale.Length > 0);
        string why = "";
        if (!d.Ok) why = "Máy chưa nghe được bài, không gửi vào kho để tránh sai.";
        else if (!TongShareAllowed()) why = "Không gửi kết quả đi, theo lựa chọn của bạn trong Cài đặt.";
        else if (song.Title.Length < 2) why = "Không đọc được tên bài nên chưa góp vào kho.";
        else if (res.Confidence < TongSendThreshold) why = "Độ tin cậy chưa đủ cao nên chưa góp vào kho.";
        else if (storeHas) why = "Kho đã có tông đã duyệt của bài này.";
        else if (td.HasVoice && td.Key.Length == 0 && voice.Length == 0) why = "Tiêu đề ghi cả tone nam lẫn nữ nhưng không khớp máy dò, chưa góp vào kho.";
        else
        {
            var sent = await TongApi.SubmitAsync(song.Title, song.Artist, res.Key, res.Bpm, res.Confidence, voice.Length == 0 ? "goc" : voice);
            why = sent.Ok
                ? sent.Status switch
                {
                    "approved" => "Đã góp vào kho tông.",
                    "kept" => "Kho đã có tông cho giọng này nên giữ nguyên.",
                    _ => "Đã gửi vào kho, chờ duyệt.",
                }
                : "Chưa gửi được vào kho" + (sent.Error.Length > 0 ? ": " + sent.Error : sent.Message.Length > 0 ? ": " + sent.Message : ".");
        }
        if (why.Length > 0)
        {
            st.Detail = detail + " " + why;
            ShowTong(st);
        }
    }

    /// <summary>Tự kiểm tra trả lời thay người dùng.</summary>
    public static Func<bool>? TongShareAnswer { get; set; }

    /// <summary>
    /// Nút Tông có được gửi dữ liệu về máy chủ không. Bản Store hỏi một lần, nói rõ gửi gì, đổi lại được
    /// trong Cài đặt; bản GitHub giữ như cũ.
    /// </summary>
    public bool TongShareAllowed()
    {
        if (!Edition.AskTongShare)
            return true;
        if (App.Settings.TongShare is bool known)
            return known;
        var ok = TongShareAnswer?.Invoke() ?? MessageBox.Show(this,
            "Để tra tông, trình duyệt cần gửi tên bài, ca sĩ và địa chỉ video về hongdangstudio.com. " +
            "Nếu nghe bài để dò, tông dò được cũng được gửi về và lưu kèm địa chỉ IP để chống gửi sai. Âm thanh không gửi đi.\n\n" +
            "Cho phép gửi không?\n\n" +
            "Chọn Không thì nút Tông vẫn nghe và dò tông trên máy này. Đổi lại lúc nào cũng được trong Cài đặt.",
            Edition.AppTitle + " – Nút Tông", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;
        App.Settings.TongShare = ok;
        App.Settings.Save();
        return ok;
    }

    void StopTongListening()
    {
        foreach (var st in TongCache.Values)
            if (st.Listening && st == _tong)
                st.Cts?.Cancel();
    }
}
