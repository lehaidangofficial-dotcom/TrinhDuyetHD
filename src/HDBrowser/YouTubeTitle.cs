using System.Text;

namespace HDBrowser;

/// <summary>
/// Tách tông, tên bài, ca sĩ từ tiêu đề video YouTube ("Karaoke Đắp Mộ Cuộc Tình Tone Nữ (Am) | Nhạc Sống",
/// "Lạc Trôi - Sơn Tùng M-TP | Official MV", "Beat Gm", "Tông nam La thứ"...).
/// Chuyển từ bộ mã C++ của Hồng Đăng Studio (youtube.cpp). Chỉ đọc chữ, không tải gì từ YouTube.
/// </summary>
public static class YouTubeTitle
{
    public sealed record TitleKeys(string Key, string KeyMale, string KeyFemale)
    {
        public bool HasVoice => KeyMale.Length > 0 || KeyFemale.Length > 0;
        public bool Empty => Key.Length == 0 && KeyMale.Length == 0 && KeyFemale.Length == 0;
        /// <summary>Tông nên hiện: tông chung, không có thì tông nữ, rồi tông nam.</summary>
        public string Main => Key.Length > 0 ? Key : KeyFemale.Length > 0 ? KeyFemale : KeyMale;
    }

    public sealed record SongName(string Title, string Artist);

    static readonly Dictionary<char, char> FoldMap = BuildFoldMap();

    static Dictionary<char, char> BuildFoldMap()
    {
        var m = new Dictionary<char, char>();
        (string chars, char to)[] groups =
        [
            ("aàáảãạăằắẳẵặâầấẩẫậAÀÁẢÃẠĂẰẮẲẴẶÂẦẤẨẪẬ", 'a'),
            ("eèéẻẽẹêềếểễệEÈÉẺẼẸÊỀẾỂỄỆ", 'e'),
            ("iìíỉĩịIÌÍỈĨỊ", 'i'),
            ("oòóỏõọôồốổỗộơờớởỡợOÒÓỎÕỌÔỒỐỔỖỘƠỜỚỞỠỢ", 'o'),
            ("uùúủũụưừứửữựUÙÚỦŨỤƯỪỨỬỮỰ", 'u'),
            ("yỳýỷỹỵYỲÝỶỸỴ", 'y'),
            ("đĐ", 'd'),
            ("♯", '#'), ("♭", 'b'),
            ("–—−", '-'),
            ("【「（〔", '('), ("】」）〕", ')'), ("｜", '|'),
        ];
        foreach (var (chars, to) in groups)
            foreach (var c in chars.Normalize(NormalizationForm.FormC))
                m[c] = to;
        return m;
    }

    static char FoldOne(char c)
    {
        if (c < 0x80) return char.ToLowerInvariant(c);
        if (FoldMap.TryGetValue(c, out var f)) return f;
        if ((c >= 0x2000 && c <= 0x206F) || char.IsSurrogate(c) || c == 0xA0 || c == 0x3000) return ' ';
        return 'x';
    }

    /// <summary>Mỗi ký tự thành một ký tự ASCII thường, bỏ dấu tiếng Việt; giữ nguyên độ dài để vị trí khớp chuỗi gốc.</summary>
    public static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(FoldOne(c));
        return sb.ToString();
    }

    static bool IsWordChar(char c) => c < 0x80 && char.IsAsciiLetterOrDigit(c);

    static bool WordAt(string f, int i, string w)
    {
        if (i < 0 || i + w.Length > f.Length || string.CompareOrdinal(f, i, w, 0, w.Length) != 0) return false;
        if (i > 0 && IsWordChar(f[i - 1])) return false;
        return i + w.Length == f.Length || !IsWordChar(f[i + w.Length]);
    }

    static bool Has(string f, int i, string w) =>
        i >= 0 && i + w.Length <= f.Length && string.CompareOrdinal(f, i, w, 0, w.Length) == 0;

    static bool ReadKey(string f, int i, out int pc, out bool minor, out int end)
    {
        pc = 0; minor = false; end = i;
        bool Edge(int k) => k >= f.Length || (!IsWordChar(f[k]) && f[k] != '#');
        string[] sol = ["do", "re", "mi", "fa", "pha", "sol", "son", "la", "si"];
        int[] pcs = [0, 2, 4, 5, 5, 7, 7, 9, 11];
        for (int k = 0; k < sol.Length; k++)
        {
            if (!WordAt(f, i, sol[k])) continue;
            int j = i + sol[k].Length;
            if (j >= f.Length || f[j] != ' ') return false;
            j++;
            int acc = 0;
            if (WordAt(f, j, "thang")) { acc = 1; j += 6; }
            else if (WordAt(f, j, "giang")) { acc = -1; j += 6; }
            if (WordAt(f, j, "thu")) { minor = true; end = j + 3; }
            else if (WordAt(f, j, "truong")) { minor = false; end = j + 6; }
            else return false;
            pc = ((pcs[k] + acc) % 12 + 12) % 12;
            return true;
        }
        if (i >= f.Length || f[i] < 'a' || f[i] > 'g') return false;
        if (i > 0 && IsWordChar(f[i - 1])) return false;
        int[] baseP = [9, 11, 0, 2, 4, 5, 7];
        pc = baseP[f[i] - 'a'];
        int p = i + 1;
        if (p < f.Length && f[p] == '#') { pc++; p++; }
        else if (p < f.Length && f[p] == 'b' && (p + 1 >= f.Length || !char.IsAsciiLetter(f[p + 1]) || f[p + 1] == 'm')) { pc--; p++; }
        minor = false;
        if (p < f.Length && f[p] == 'm')
        {
            if (Has(f, p, "major") && Edge(p + 5)) p += 5;
            else if (Has(f, p, "maj") && Edge(p + 3)) p += 3;
            else if (Has(f, p, "minor") && Edge(p + 5)) { minor = true; p += 5; }
            else if (Has(f, p, "min") && Edge(p + 3)) { minor = true; p += 3; }
            else if (Edge(p + 1)) { minor = true; p += 1; }
            else return false;
        }
        else if (!Edge(p))
            return false;
        else if (p + 1 < f.Length && f[p] == ' ')
        {
            if (WordAt(f, p + 1, "minor") || WordAt(f, p + 1, "thu")) { minor = true; p = p + 1 + (f[p + 1] == 'm' ? 5 : 3); }
            else if (WordAt(f, p + 1, "major")) p += 6;
            else if (WordAt(f, p + 1, "truong")) p += 7;
        }
        pc = (pc % 12 + 12) % 12;
        end = p;
        return true;
    }

    static readonly string[] Markers = ["tone", "tong", "beat", "key", "giong"];

    readonly record struct KeySpan(int Start, int End, int Pc, bool Minor, int Voice); // Voice: 0 chung, 1 nam, 2 nữ

    static List<KeySpan> FindKeys(string f)
    {
        var o = new List<KeySpan>();
        for (int i = 0; i < f.Length; i++)
        {
            foreach (var w in Markers)
            {
                if (!WordAt(f, i, w)) continue;
                int j = i + w.Length;
                while (j < f.Length && f[j] == ' ') j++;
                int g = 0;
                if (WordAt(f, j, "nam")) { g = 1; j += 3; }
                else if (WordAt(f, j, "nu")) { g = 2; j += 2; }
                while (j < f.Length && (f[j] == ' ' || f[j] == ':' || f[j] == '-' || f[j] == '(' || f[j] == '[' || f[j] == '|')) j++;
                if (ReadKey(f, j, out int pc, out bool minor, out int end)) o.Add(new KeySpan(i, end, pc, minor, g));
                else if (g != 0) o.Add(new KeySpan(i, j, -1, false, g));
                break;
            }
        }
        return o;
    }

    public static TitleKeys ExtractKeys(string? title)
    {
        if (string.IsNullOrEmpty(title)) return new("", "", "");
        var s = title.Normalize(NormalizationForm.FormC);
        var f = Fold(s);
        string key = "", male = "", female = "";
        foreach (var d in FindKeys(f))
        {
            if (d.Pc < 0) continue;
            var name = KeyDetector.KeyName(d.Pc, d.Minor);
            if (d.Voice == 1) { if (male.Length == 0) male = name; }
            else if (d.Voice == 2) { if (female.Length == 0) female = name; }
            else if (key.Length == 0) key = name;
        }
        if (key.Length == 0 && male.Length == 0 && female.Length == 0)
        {
            for (int i = 0; i < f.Length; i++)
            {
                if (f[i] != '(' && f[i] != '[') continue;
                int j = i + 1;
                while (j < f.Length && f[j] == ' ') j++;
                if (!ReadKey(f, j, out int pc, out bool minor, out int end)) continue;
                while (end < f.Length && f[end] == ' ') end++;
                if (end < f.Length && (f[end] == ')' || f[end] == ']')) { key = KeyDetector.KeyName(pc, minor); break; }
            }
        }
        return new(key, male, female);
    }

    static readonly string[] Junk =
    [
        "official music video", "official mv", "official video", "lyric video", "lyrics video",
        "nhac song", "song ca", "phoi moi", "de hat", "hay nhat", "ban goc", "sang tac",
        "ca si", "beat chuan", "karaoke", "kara", "beat", "tone", "mv", "official", "lyrics",
        "lyric", "audio", "video", "4k", "hd", "full", "live", "cover", "remix",
        "instrumental", "music", "st",
    ];

    /// <summary>
    /// Các cách tách tên bài / ca sĩ từ tiêu đề: cách thường ("Bài - Ca sĩ") trước, rồi đến
    /// cách ngược ("Ca sĩ - Bài (Live)") để còn tra kho khi tiêu đề đặt tên ca sĩ trước.
    /// </summary>
    public static List<SongName> ExtractSongs(string? title)
    {
        var result = new List<SongName>();
        if (string.IsNullOrWhiteSpace(title)) return result;
        var s = title.Normalize(NormalizationForm.FormC);
        var f = Fold(s);
        var keep = Enumerable.Repeat(true, s.Length).ToArray();
        int depth = 0;
        for (int i = 0; i < f.Length; i++)
        {
            if (f[i] == '(' || f[i] == '[') depth++;
            if (depth > 0) keep[i] = false;
            if ((f[i] == ')' || f[i] == ']') && depth > 0) depth--;
        }
        foreach (var d in FindKeys(f))
            for (int k = d.Start; k < d.End; k++) keep[k] = false;
        var drop = new bool[s.Length];
        for (int i = 0; i < f.Length; i++)
            foreach (var c in Junk)
                if (WordAt(f, i, c))
                {
                    for (int k = i; k < i + c.Length; k++) drop[k] = true;
                    break;
                }

        var parts = new List<(int a, int b, bool afterDash)>();
        int start = 0;
        bool afterDash = false;
        for (int i = 0; i <= f.Length; i++)
        {
            bool cut = false, dash = false;
            int skip = 0;
            if (i == f.Length) cut = true;
            else if (f[i] == '|') { cut = true; skip = 1; }
            else if (f[i] == '/' && i + 1 < f.Length && f[i + 1] == '/') { cut = true; skip = 2; }
            else if ((f[i] == '-' || f[i] == '~') && i > 0 && f[i - 1] == ' ' && i + 1 < f.Length && f[i + 1] == ' ') { cut = true; dash = true; skip = 1; }
            if (!cut) continue;
            parts.Add((start, i, afterDash));
            afterDash = dash;
            start = i + skip;
            i += skip > 0 ? skip - 1 : 0;
        }

        static bool Trash(char c) => c is ' ' or '-' or ':' or ',' or '.' or '~' or '*' or '"' or '\'' or '#' or '|' or '/' or '\u2013' or '\u2014';

        string Clean((int a, int b, bool afterDash) p, out bool removed)
        {
            var o = new StringBuilder();
            removed = false;
            for (int k = p.a; k < p.b; k++)
            {
                if (!keep[k] || drop[k]) { if (f[k] != ' ') removed = true; o.Append(' '); continue; }
                o.Append(s[k]);
            }
            var r = new StringBuilder();
            foreach (var c in o.ToString())
            {
                if (c == ' ' && (r.Length == 0 || r[^1] == ' ')) continue;
                r.Append(c);
            }
            var t = r.ToString();
            int e = t.Length;
            while (e > 0 && Trash(t[e - 1])) e--;
            int b = 0;
            while (b < e && Trash(t[b])) b++;
            return t[b..e];
        }

        var cleaned = new List<(string Text, bool Removed, bool AfterDash)>(parts.Count);
        foreach (var p in parts)
            cleaned.Add((Clean(p, out bool removed), removed, p.afterDash));

        int first = cleaned.FindIndex(c => c.Text.Length >= 2);
        if (first < 0)
            return result;
        var head = cleaned[first];
        var artist = "";
        if (first + 1 < cleaned.Count)
        {
            var next = cleaned[first + 1];
            if (next.AfterDash && !next.Removed && next.Text.Length >= 2 && next.Text.Length <= 40)
                artist = next.Text;
        }
        result.Add(new SongName(head.Text, artist));
        // Tiêu đề kiểu "Ca sĩ - Bài (Live)": thử thêm tên bài ở vế sau, ca sĩ là vế trước.
        if (first + 1 < cleaned.Count && cleaned[first + 1].AfterDash)
        {
            var second = cleaned[first + 1];
            if (second.Text.Length >= 2 && second.Text.Length <= 80 &&
                !string.Equals(second.Text, head.Text, StringComparison.OrdinalIgnoreCase))
                result.Add(new SongName(second.Text, head.Text.Length <= 40 ? head.Text : ""));
        }
        return result;
    }

    public static SongName ExtractSong(string? title)
    {
        var all = ExtractSongs(title);
        return all.Count > 0 ? all[0] : new("", "");
    }

    /// <summary>Bỏ số thông báo "(3) " ở đầu và đuôi " - YouTube" của tiêu đề trang.</summary>
    public static string FromPageTitle(string? pageTitle)
    {
        if (string.IsNullOrWhiteSpace(pageTitle)) return "";
        var s = pageTitle.Trim();
        var f = Fold(s);
        int cut = -1;
        for (int i = 0; i + 10 <= f.Length; i++)
            if (f[i] == ' ' && f[i + 1] == '-' && f[i + 2] == ' ' && Has(f, i + 3, "youtube") &&
                (i + 10 == f.Length || !IsWordChar(f[i + 10]) || Has(f, i + 10, " music")))
                cut = i;
        if (cut < 0) cut = s.Length;
        int a = 0;
        if (s.Length > 0 && s[0] == '(')
        {
            int j = 1;
            while (j < f.Length && char.IsAsciiDigit(f[j])) j++;
            if (j > 1 && j < f.Length && f[j] == ')') { a = j + 1; while (a < f.Length && f[a] == ' ') a++; }
        }
        return cut <= a ? "" : s[a..cut].Trim();
    }

    /// <summary>Trang xem video YouTube (watch, shorts, music) để hiện nút Tông.</summary>
    public static bool IsYouTubeWatch(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            return false;
        var h = u.Host.ToLowerInvariant();
        if (h != "youtube.com" && !h.EndsWith(".youtube.com", StringComparison.Ordinal))
            return false;
        return (u.AbsolutePath == "/watch" && u.Query.Contains("v=")) || u.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal) ||
               u.AbsolutePath.StartsWith("/live/", StringComparison.Ordinal);
    }
}
