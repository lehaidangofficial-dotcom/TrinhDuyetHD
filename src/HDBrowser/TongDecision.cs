namespace HDBrowser;

/// <summary>Đối chiếu máy dò + tiêu đề + web để chọn tông (theo tu_dong.cpp).</summary>
public static class TongDecision
{
    public sealed class Outcome
    {
        public bool Ok;
        public string Key = "", KeyVi = "", Reason = "", Message = "";
        public double Confidence, Bpm;
    }

    static int Relative(int k) => k < 12 ? 12 + (k + 9) % 12 : (k - 12 + 3) % 12;

    public static Outcome Decide(KeyDetector.Result d, YouTubeTitle.TitleKeys td, TongApi.Lookup? web)
    {
        var kq = new Outcome { Bpm = d.Bpm };
        var title = new List<int>();
        foreach (var s in new[] { td.Key, td.KeyMale, td.KeyFemale })
        {
            int k = KeyDetector.KeyIndex(s);
            if (k >= 0) title.Add(k);
        }
        var webK = new List<int>();
        bool webVerified = false;
        if (web is { Found: true })
        {
            webVerified = web.Verified;
            foreach (var s in new[] { web.Key, web.KeyMale, web.KeyFemale })
            {
                int k = KeyDetector.KeyIndex(s);
                if (k >= 0) webK.Add(k);
            }
        }
        string Name(int k) => KeyDetector.KeyName(k % 12, k >= 12);

        if (!d.Ok)
        {
            int k = title.Count > 0 ? title[0] : webK.Count > 0 ? webK[0] : -1;
            if (k < 0) { kq.Message = d.Message; return kq; }
            kq.Ok = true;
            kq.Key = Name(k);
            kq.KeyVi = KeyDetector.KeyNameVi(k % 12, k >= 12);
            kq.Confidence = title.Count > 0 ? 0.6 : (webVerified ? 0.6 : 0.4);
            kq.Reason = title.Count > 0 ? "Lấy theo tông ghi trên tiêu đề video (máy chưa nghe được)." : "Lấy theo tông trên web (máy chưa nghe được).";
            if (web is { Bpm: > 0 }) kq.Bpm = web.Bpm;
            kq.Message = d.Message;
            return kq;
        }

        var score = Enumerable.Repeat(-1.0, 24).ToArray();
        foreach (var u in d.Top)
        {
            int k = KeyDetector.KeyIndex(u.Key);
            if (k >= 0) score[k] = u.Score;
        }
        int may = KeyDetector.KeyIndex(d.Key);
        score[may] = Math.Max(score[may], d.Top.Count == 0 ? 0.0 : d.Top[0].Score);
        var total = new double[24];
        for (int k = 0; k < 24; k++)
            total[k] = score[k] + (title.Contains(k) ? 0.08 : 0.0) + (webK.Contains(k) ? (webVerified ? 0.03 : 0.015) : 0.0);
        int chon = may;
        for (int k = 0; k < 24; k++) if (total[k] > total[chon] + 1e-9) chon = k;
        if (!title.Contains(chon) && title.Contains(Relative(chon))) chon = Relative(chon);

        double conf = d.Confidence;
        string cach;
        if (title.Contains(chon))
        {
            conf = Math.Max(conf, chon == may ? 0.95 : 0.85);
            cach = chon == may ? $"Máy dò ra {Name(chon)}, khớp với tông ghi trên tiêu đề video."
                               : $"Máy dò nghiêng về {d.Key}, tiêu đề video ghi {Name(chon)} (cùng bộ nốt), chọn theo tiêu đề.";
        }
        else if (title.Count > 0)
        {
            conf *= 0.7;
            cach = $"Máy dò ra {Name(chon)}, khác tông ghi trên tiêu đề ({td.Main}): video có thể đã nâng/hạ tông, chọn theo máy dò.";
        }
        else
            cach = $"Máy dò ra {Name(chon)}.";
        if (webK.Contains(chon))
        {
            if (chon == may || title.Contains(chon)) conf = Math.Max(conf, webVerified ? 0.9 : 0.8);
            cach += " Trùng với tông trên web.";
        }
        else if (webK.Count > 0)
            cach += $" Web ghi {web!.Key} (bài gốc, video này có thể khác tông).";
        if (d.Segments >= 2 && d.Agreement < 0.6) cach += " Các đoạn trong bài chưa đồng ý hẳn với nhau.";

        kq.Ok = true;
        kq.Key = Name(chon);
        kq.KeyVi = KeyDetector.KeyNameVi(chon % 12, chon >= 12);
        kq.Confidence = Math.Round(Math.Clamp(conf, 0.0, 1.0) * 100.0) / 100.0;
        kq.Reason = cach;
        if (kq.Bpm <= 0 && web is { Found: true, Bpm: > 0 }) kq.Bpm = web.Bpm;
        return kq;
    }
}
