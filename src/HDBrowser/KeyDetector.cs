using System.Numerics;

namespace HDBrowser;

/// <summary>
/// Dò tông (key) và BPM từ âm thanh. Chuyển từ bộ mã C++ "tra tông, dò tông" của Hồng Đăng Studio (do_tong.cpp):
/// hạ mẫu về ~11 kHz, FFT, đỉnh phổ 60-2000 Hz, bù lệch dây, chromagram cả bài và dải bass,
/// so tương quan với hồ sơ tông Krumhansl-Kessler, Temperley, Aarden; chia đoạn 12 giây bỏ phiếu;
/// phân xử cặp tông song song (Am/C) bằng hợp âm chủ, bass và nốt cảm âm. BPM: spectral flux + tự tương quan.
/// </summary>
public static class KeyDetector
{
    public sealed class Options
    {
        public bool EstimateBpm = true;
        public double MaxSeconds = 240.0;
        public double A4 = 440.0;
        public double BpmMin = 60.0;
        public double BpmMax = 200.0;
    }

    public sealed record Candidate(string Key, double Score);

    public sealed class Result
    {
        public bool Ok;
        public string Key = "";
        public int Root = -1;
        public bool Minor;
        public string KeyVi = "";
        public double Confidence;
        public string RelativeKey = "";
        public double Bpm;
        public double CentsOff;
        public int Segments;
        public double Agreement = 1.0;
        public double SecondsAnalyzed;
        public List<Candidate> Top = [];
        public string Message = "";
    }

    // ---------------- FFT cơ số 2 ----------------
    sealed class Fft
    {
        readonly int _n;
        readonly Complex[] _tw;
        readonly int[] _rev;

        public Fft(int n)
        {
            _n = n;
            _tw = new Complex[n / 2];
            _rev = new int[n];
            for (int k = 0; k < n / 2; k++)
                _tw[k] = Complex.FromPolarCoordinates(1.0, -2.0 * Math.PI * k / n);
            int bits = 0;
            while ((1 << bits) < n) bits++;
            for (int i = 0; i < n; i++)
            {
                int r = 0;
                for (int b = 0; b < bits; b++)
                    if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
                _rev[i] = r;
            }
        }

        public int Size => _n;

        public void Run(Complex[] a)
        {
            for (int i = 0; i < _n; i++)
                if (i < _rev[i]) (a[i], a[_rev[i]]) = (a[_rev[i]], a[i]);
            for (int len = 2; len <= _n; len <<= 1)
            {
                int half = len / 2, step = _n / len;
                for (int i = 0; i < _n; i += len)
                    for (int j = 0; j < half; j++)
                    {
                        var u = a[i + j];
                        var v = a[i + j + half] * _tw[j * step];
                        a[i + j] = u + v;
                        a[i + j + half] = u - v;
                    }
            }
        }
    }

    static double[] Hann(int n)
    {
        var w = new double[n];
        for (int i = 0; i < n; i++) w[i] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / n);
        return w;
    }

    static void Spectrum(Fft fft, double[] win, float[] x, int offset, Complex[] buf, double[] mag)
    {
        int n = fft.Size;
        for (int i = 0; i < n; i++) buf[i] = new Complex(x[offset + i] * win[i], 0.0);
        fft.Run(buf);
        for (int k = 0; k <= n / 2; k++) mag[k] = buf[k].Magnitude;
    }

    static float[] Decimate(float[] x, int start, int n, int factor)
    {
        if (factor <= 1)
        {
            var c = new float[n];
            Array.Copy(x, start, c, 0, n);
            return c;
        }
        int taps = 16 * factor + 1;
        double fc = 0.45 / factor;
        var h = new double[taps];
        int mid = taps / 2;
        double sum = 0;
        for (int i = 0; i < taps; i++)
        {
            int t = i - mid;
            double sinc = t == 0 ? 2.0 * fc : Math.Sin(2.0 * Math.PI * fc * t) / (Math.PI * t);
            double w = 0.42 - 0.5 * Math.Cos(2.0 * Math.PI * i / (taps - 1)) + 0.08 * Math.Cos(4.0 * Math.PI * i / (taps - 1));
            h[i] = sinc * w;
            sum += h[i];
        }
        for (int i = 0; i < taps; i++) h[i] /= sum;
        var y = new List<float>(n / factor + 1);
        for (long c = 0; c < n; c += factor)
        {
            double acc = 0;
            for (int i = 0; i < taps; i++)
            {
                long idx = c + i - mid;
                if (idx >= 0 && idx < n) acc += h[i] * x[start + idx];
            }
            y.Add((float)acc);
        }
        return y.ToArray();
    }

    static readonly double[] KKMajor = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    static readonly double[] KKMinor = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];
    static readonly double[] TempMajor = [5.0, 2.0, 3.5, 2.0, 4.5, 4.0, 2.0, 4.5, 2.0, 3.5, 1.5, 4.0];
    static readonly double[] TempMinor = [5.0, 2.0, 3.5, 4.5, 2.0, 4.0, 2.0, 4.5, 3.5, 2.0, 1.5, 4.0];
    static readonly double[] AardMajor = [17.7661, 0.145624, 14.9265, 0.160186, 19.8049, 11.3587, 0.291248, 22.062, 0.145624, 8.15494, 0.232998, 4.95122];
    static readonly double[] AardMinor = [18.2648, 0.737619, 14.0499, 16.8599, 0.702494, 14.4362, 0.702494, 18.6161, 4.56621, 1.93186, 7.37619, 1.75623];

    static double Pearson(double[] a, int ao, double[] b, int n)
    {
        double ma = 0, mb = 0;
        for (int i = 0; i < n; i++) { ma += a[ao + i]; mb += b[i]; }
        ma /= n; mb /= n;
        double sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < n; i++)
        {
            double da = a[ao + i] - ma, db = b[i] - mb;
            sab += da * db; saa += da * da; sbb += db * db;
        }
        if (saa <= 1e-18 || sbb <= 1e-18) return 0;
        return sab / Math.Sqrt(saa * sbb);
    }

    static double KeyScore(double[] c, int co, int root, bool minor)
    {
        var profs = minor ? new[] { KKMinor, TempMinor, AardMinor } : new[] { KKMajor, TempMajor, AardMajor };
        var rot = new double[12];
        double s = 0;
        foreach (var p in profs)
        {
            for (int i = 0; i < 12; i++) rot[(i + root) % 12] = p[i];
            s += Pearson(c, co, rot, 12);
        }
        return s / 3.0;
    }

    readonly record struct Peak(double Pitch, double Amp, int Frame);

    static double EstimateBpm(float[] all, double fs, double bpmMin, double bpmMax)
    {
        const int n = 512, hop = 128;
        int maxLen = (int)(120.0 * fs);
        int off = all.Length > maxLen ? (all.Length - maxLen) / 2 : 0;
        int len = Math.Min(all.Length, maxLen);
        if (len < n * 8) return 0;
        var fft = new Fft(n);
        var win = Hann(n);
        var buf = new Complex[n];
        var mag = new double[n / 2 + 1];
        var prev = new double[n / 2 + 1];
        var flux = new List<double>();
        int kMax = Math.Min(n / 2, (int)(8000.0 / fs * n));
        for (int pos = 0; pos + n <= len; pos += hop)
        {
            Spectrum(fft, win, all, off + pos, buf, mag);
            double f = 0;
            for (int k = 1; k <= kMax; k++)
            {
                double v = Math.Log(1 + 1000.0 * mag[k]);
                double d = v - prev[k];
                if (d > 0) f += d;
                prev[k] = v;
            }
            flux.Add(f);
        }
        if (flux.Count < 64) return 0;
        double fps = fs / hop;
        int w = Math.Max(1, (int)(fps * 0.25));
        var on = new double[flux.Count];
        var pre = new double[flux.Count + 1];
        for (int i = 0; i < flux.Count; i++) pre[i + 1] = pre[i] + flux[i];
        for (int i = 0; i < flux.Count; i++)
        {
            int a = i > w ? i - w : 0, b = Math.Min(flux.Count, i + w + 1);
            double m = (pre[b] - pre[a]) / (b - a);
            on[i] = Math.Max(0.0, flux[i] - m);
        }
        int lagMin = Math.Max(1, (int)Math.Floor(60.0 * fps / bpmMax));
        int lagMax = (int)Math.Ceiling(60.0 * fps / bpmMin);
        if (lagMax * 4 + 2 >= on.Length) return 0;
        var ac = new double[lagMax * 4 + 2];
        for (int lag = 1; lag < ac.Length; lag++)
        {
            double s = 0;
            for (int i = 0; i + lag < on.Length; i++) s += on[i] * on[i + lag];
            ac[lag] = s / (on.Length - lag);
        }
        double best = -1, bestLag = 0;
        for (int lag = lagMin; lag <= lagMax; lag++)
        {
            double comb = ac[lag] + 0.5 * ac[2 * lag] + 0.33 * ac[3 * lag] + 0.25 * ac[4 * lag];
            double bpm0 = 60.0 * fps / lag;
            double oct = Math.Log2(bpm0 / 120.0);
            double prior = Math.Exp(-0.5 * oct * oct / (0.9 * 0.9));
            double s = comb * prior;
            if (s > best) { best = s; bestLag = lag; }
        }
        if (best <= 0) return 0;
        int L = (int)bestLag;
        if (L > 1 && L + 1 < ac.Length)
        {
            double a = ac[L - 1], b = ac[L], c = ac[L + 1];
            double den = a - 2 * b + c;
            if (Math.Abs(den) > 1e-12)
            {
                double d = 0.5 * (a - c) / den;
                if (d > -1 && d < 1) bestLag += d;
            }
        }
        double bpm = 60.0 * fps / bestLag;
        return Math.Round(bpm * 10.0) / 10.0;
    }

    // ---------------- Tên tông ----------------
    static readonly string[] MajNames = ["C", "C#", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"];
    static readonly string[] MinNames = ["Cm", "C#m", "Dm", "Ebm", "Em", "Fm", "F#m", "Gm", "G#m", "Am", "Bbm", "Bm"];
    static readonly string[] MajVi = ["Đô", "Đô thăng", "Rê", "Mi giáng", "Mi", "Fa", "Fa thăng", "Son", "La giáng", "La", "Si giáng", "Si"];
    static readonly string[] MinVi = ["Đô", "Đô thăng", "Rê", "Mi giáng", "Mi", "Fa", "Fa thăng", "Son", "Son thăng", "La", "Si giáng", "Si"];

    public static string KeyName(int root, bool minor)
    {
        root = ((root % 12) + 12) % 12;
        return minor ? MinNames[root] : MajNames[root];
    }

    public static string KeyNameVi(int root, bool minor)
    {
        root = ((root % 12) + 12) % 12;
        return (minor ? MinVi[root] : MajVi[root]) + (minor ? " thứ" : " trưởng");
    }

    public static Result Detect(float[] mono, int sampleRate, Options? opt = null)
    {
        opt ??= new Options();
        var kq = new Result();
        if (mono == null || sampleRate < 8000) { kq.Message = "Thiếu dữ liệu hoặc sample rate không hợp lệ."; return kq; }
        if (mono.Length < sampleRate * 3) { kq.Message = "Đoạn âm thanh quá ngắn (cần ít nhất 3 giây)."; return kq; }

        int start = 0, len = mono.Length;
        if (opt.MaxSeconds > 0)
        {
            int maxLen = (int)(opt.MaxSeconds * sampleRate);
            if (len > maxLen) { start = (mono.Length - maxLen) / 2; len = maxLen; }
        }

        int factor = Math.Max(1, (int)Math.Floor(sampleRate / 11025.0 + 0.5));
        var x = Decimate(mono, start, len, factor);
        double fs = (double)sampleRate / factor;

        int N = fs > 16000 ? 8192 : 4096, hop = N / 2;
        if (x.Length < N * 2) { kq.Message = "Đoạn âm thanh quá ngắn."; return kq; }
        var fft = new Fft(N);
        var win = Hann(N);
        var buf = new Complex[N];
        var mag = new double[N / 2 + 1];
        const double fLo = 60.0, fHi = 2000.0, fBass = 250.0;
        int kLo = Math.Max(2, (int)(fLo * N / fs));
        int kHi = Math.Min(N / 2 - 1, (int)(fHi * N / fs) + 1);

        var peaks = new List<Peak>();
        var frameEnergy = new List<double>();
        for (int pos = 0; pos + N <= x.Length; pos += hop)
        {
            Spectrum(fft, win, x, pos, buf, mag);
            double mx = 0, en = 0;
            for (int k = kLo; k <= kHi; k++) { mx = Math.Max(mx, mag[k]); en += mag[k] * mag[k]; }
            int fi = frameEnergy.Count;
            frameEnergy.Add(en);
            if (mx <= 1e-9) continue;
            double thr = mx * 0.01;
            for (int k = kLo; k <= kHi; k++)
            {
                double m0 = mag[k];
                if (m0 < thr || m0 <= mag[k - 1] || m0 < mag[k + 1]) continue;
                double a = Math.Log(mag[k - 1] + 1e-12), b = Math.Log(m0 + 1e-12), c = Math.Log(mag[k + 1] + 1e-12);
                double den = a - 2 * b + c;
                double d = Math.Abs(den) > 1e-12 ? 0.5 * (a - c) / den : 0.0;
                d = Math.Clamp(d, -0.5, 0.5);
                double f = (k + d) * fs / N;
                if (f < fLo || f > fHi) continue;
                double amp = Math.Exp(b - 0.25 * (a - c) * d);
                peaks.Add(new Peak(69.0 + 12.0 * Math.Log2(f / opt.A4), amp, fi));
            }
        }
        if (peaks.Count == 0) { kq.Message = "Không thấy nốt nhạc nào (âm thanh im lặng?)."; return kq; }

        double cs = 0, sn = 0;
        foreach (var p in peaks)
        {
            double frac = p.Pitch - Math.Floor(p.Pitch);
            double w = Math.Sqrt(p.Amp);
            cs += w * Math.Cos(2 * Math.PI * frac);
            sn += w * Math.Sin(2 * Math.PI * frac);
        }
        double offset = Math.Atan2(sn, cs) / (2 * Math.PI);
        kq.CentsOff = Math.Round(offset * 1000.0) / 10.0;

        double maxEnergy = frameEnergy.Max();
        int nf = frameEnergy.Count;
        var frameChroma = new double[nf * 12];
        var frameBass = new double[nf * 12];
        foreach (var p in peaks)
        {
            double q = p.Pitch - offset;
            double r = Math.Round(q, MidpointRounding.AwayFromZero);
            double dist = Math.Abs(q - r);
            double w = Math.Sqrt(p.Amp) * (1.0 - dist);
            int pc = (int)((((long)r % 12) + 12) % 12);
            frameChroma[p.Frame * 12 + pc] += w;
            double f = opt.A4 * Math.Pow(2.0, (p.Pitch - 69.0) / 12.0);
            if (f < fBass) frameBass[p.Frame * 12 + pc] += w;
        }

        double SumRange(int f0, int f1, double[] chroma, double[] bass)
        {
            double tongW = 0;
            Array.Clear(chroma);
            Array.Clear(bass);
            for (int fi = f0; fi < f1; fi++)
            {
                if (frameEnergy[fi] < maxEnergy * 1e-5) continue;
                double wf = Math.Pow(frameEnergy[fi] / maxEnergy, 0.25);
                double m1 = 0, m2 = 0;
                for (int i = 0; i < 12; i++) { m1 = Math.Max(m1, frameChroma[fi * 12 + i]); m2 = Math.Max(m2, frameBass[fi * 12 + i]); }
                for (int i = 0; i < 12; i++)
                {
                    if (m1 > 0) chroma[i] += wf * frameChroma[fi * 12 + i] / m1;
                    if (m2 > 0) bass[i] += wf * frameBass[fi * 12 + i] / m2;
                }
                tongW += wf;
            }
            return tongW;
        }

        static void Score24(double[] chroma, double[] bass, double[] outp)
        {
            double bassSum = bass.Sum();
            for (int thu = 0; thu < 2; thu++)
                for (int g = 0; g < 12; g++)
                {
                    double s = KeyScore(chroma, 0, g, thu != 0);
                    if (bassSum > 0) s = 0.8 * s + 0.2 * KeyScore(bass, 0, g, thu != 0);
                    outp[thu * 12 + g] = s;
                }
        }

        static void Best2(double[] sc, out int i1, out int i2)
        {
            i1 = 0; i2 = 1;
            if (sc[i2] > sc[i1]) (i1, i2) = (i2, i1);
            for (int k = 2; k < 24; k++)
            {
                if (sc[k] > sc[i1]) { i2 = i1; i1 = k; }
                else if (sc[k] > sc[i2]) i2 = k;
            }
        }

        var chromaAll = new double[12];
        var bassAll = new double[12];
        var total = new double[24];
        SumRange(0, nf, chromaAll, bassAll);
        Score24(chromaAll, bassAll, total);

        int segFrames = Math.Max(8, (int)(12.0 * fs / hop));
        var votes = new double[24];
        double voteSum = 0;
        int soDoan = 0;
        if (nf >= segFrames * 2)
        {
            var c = new double[12];
            var bs = new double[12];
            var sc = new double[24];
            for (int f0 = 0; f0 + segFrames / 2 <= nf; f0 += segFrames)
            {
                int f1 = Math.Min(nf, f0 + segFrames);
                double w = SumRange(f0, f1, c, bs);
                if (w <= 0) continue;
                Score24(c, bs, sc);
                Best2(sc, out int j1, out int j2);
                double v = w * (0.02 + Math.Max(0.0, sc[j1] - sc[j2]));
                votes[j1] += v;
                voteSum += v;
                soDoan++;
            }
        }
        if (voteSum > 0)
            for (int k = 0; k < 24; k++) total[k] += 0.1 * votes[k] / voteSum;

        var chordTime = new double[24];
        double chordSum = 0;
        for (int fi = 0; fi < nf; fi++)
        {
            if (frameEnergy[fi] < maxEnergy * 1e-4) continue;
            int co = fi * 12;
            double mean = 0, mx = 0, bmx = 0;
            int bassPc = -1;
            for (int i = 0; i < 12; i++)
            {
                mean += frameChroma[co + i];
                mx = Math.Max(mx, frameChroma[co + i]);
                if (frameBass[co + i] > bmx) { bmx = frameBass[co + i]; bassPc = i; }
            }
            if (mx <= 0) continue;
            mean /= 12.0;
            int best = -1;
            double bestS = 0;
            for (int q = 0; q < 2; q++)
                for (int r = 0; r < 12; r++)
                {
                    double s3 = frameChroma[co + r] + frameChroma[co + (r + (q != 0 ? 3 : 4)) % 12] + frameChroma[co + (r + 7) % 12] - 3.0 * mean;
                    double sc = s3 / mx + (r == bassPc ? 0.5 : 0.0);
                    if (sc > bestS) { bestS = sc; best = q * 12 + r; }
                }
            if (best < 0) continue;
            double wf = Math.Pow(frameEnergy[fi] / maxEnergy, 0.25);
            chordTime[best] += wf;
            chordSum += wf;
        }
        if (chordSum > 0)
        {
            for (int k = 0; k < 24; k++)
            {
                int g = k % 12;
                bool thu = k >= 12;
                double tonic = chordTime[(thu ? 12 : 0) + g] / chordSum;
                double dom = chordTime[(g + 7) % 12] / chordSum + (thu ? chordTime[12 + (g + 7) % 12] / chordSum : 0.0);
                total[k] += 0.1 * tonic + 0.03 * dom;
            }
        }

        Best2(total, out int b1, out _);
        int chosen = b1;
        double pairConf = -1;
        {
            int maj = b1 < 12 ? b1 : (b1 - 12 + 3) % 12;
            int mnr = (maj + 9) % 12;
            int iMaj = maj, iMin = 12 + mnr;
            double cm = 0, bm = 0;
            for (int i = 0; i < 12; i++) { cm = Math.Max(cm, chromaAll[i]); bm = Math.Max(bm, bassAll[i]); }
            double C(int i) => cm > 0 ? chromaAll[((i % 12) + 12) % 12] / cm : 0.0;
            double B(int i) => bm > 0 ? bassAll[((i % 12) + 12) % 12] / bm : 0.0;
            double CT(int idx) => chordSum > 0 ? chordTime[idx] / chordSum : 0.0;
            double evMaj = CT(maj) + 0.25 * CT((maj + 7) % 12) + 0.15 * B(maj);
            double evMin = CT(12 + mnr) + 0.25 * (CT((mnr + 7) % 12) + CT(12 + (mnr + 7) % 12)) + 0.15 * B(mnr) +
                           0.1 * Math.Max(0.0, C(mnr + 11) - 0.5 * C(mnr + 10));
            double d = evMin - evMaj;
            double rel = Math.Abs(d) / (evMin + evMaj + 1e-9);
            int theoBang = d > 0 ? iMin : iMaj;
            if (Math.Abs(d) > 0.04 && (theoBang == b1 || rel > 0.15))
            {
                chosen = theoBang;
                pairConf = 1.0 - Math.Exp(-Math.Abs(d) * 12.0);
            }
            else if (total[iMin] - total[iMaj] > -0.08 && total[iMin] - total[iMaj] < 0.08)
            {
                double eMaj = B(maj) + 0.5 * B(maj + 7) + 0.5 * C(maj);
                double eMin = B(mnr) + 0.5 * B(mnr + 7) + 0.5 * C(mnr) + Math.Max(0.0, C(mnr + 11) - 0.5 * C(mnr + 10));
                double diff = (eMin - eMaj) / (eMin + eMaj + 1e-9);
                if (Math.Abs(diff) > 0.15) chosen = diff > 0 ? iMin : iMaj;
                pairConf = 0.35;
            }
            if (chosen != b1) total[chosen] = Math.Max(total[chosen], total[b1] + 1e-6);
        }

        var order = Enumerable.Range(0, 24).ToArray();
        // Sắp xếp ổn định giống std::sort về kết quả đầu (giá trị bằng nhau hiếm gặp).
        order = order.OrderByDescending(k => total[k]).ToArray();
        foreach (int k in order) kq.Top.Add(new Candidate(KeyName(k % 12, k >= 12), Math.Round(total[k] * 1000.0) / 1000.0));

        int bi = order[0];
        kq.Root = bi % 12;
        kq.Minor = bi >= 12;
        kq.Key = KeyName(kq.Root, kq.Minor);
        kq.KeyVi = KeyNameVi(kq.Root, kq.Minor);
        kq.RelativeKey = kq.Minor ? KeyName(kq.Root + 3, false) : KeyName(kq.Root + 9, true);
        kq.Segments = soDoan;
        kq.Agreement = voteSum > 0 ? Math.Round(votes[bi] / voteSum * 100.0) / 100.0 : 1.0;
        double gap = total[order[0]] - total[order[1]];
        double conf = Math.Clamp(total[bi] / 0.7, 0.0, 1.0) * (1.0 - Math.Exp(-gap * 25.0));
        if (pairConf >= 0)
        {
            int relIdx = kq.Minor ? (kq.Root + 3) % 12 : 12 + (kq.Root + 9) % 12;
            int third = -1;
            foreach (int k in order) if (k != bi && k != relIdx) { third = k; break; }
            double gapSet = third >= 0 ? Math.Max(total[order[0]], total[relIdx]) - total[third] : 0.3;
            conf = Math.Clamp(total[bi] / 0.7, 0.0, 1.0) * (1.0 - Math.Exp(-gapSet * 25.0)) * pairConf;
        }
        if (voteSum > 0) conf *= 0.6 + 0.4 * kq.Agreement;
        kq.Confidence = Math.Round(Math.Clamp(conf, 0.0, 1.0) * 100.0) / 100.0;
        kq.SecondsAnalyzed = x.Length / fs;
        kq.Ok = true;

        if (opt.EstimateBpm) kq.Bpm = EstimateBpm(x, fs, opt.BpmMin, opt.BpmMax);
        return kq;
    }

    // ---------------- Đọc tên tông ----------------
    public static bool ParseKey(string? name, out int root, out bool minor)
    {
        root = 0; minor = false;
        if (string.IsNullOrWhiteSpace(name)) return false;
        var s = name.Normalize(System.Text.NormalizationForm.FormC).Replace('♯', '#').Replace('♭', 'b').Trim();
        if (s.Length == 0) return false;
        var l = YouTubeTitle.Fold(s);
        string[] sol = ["do", "re", "mi", "fa", "pha", "sol", "son", "la", "si"];
        int[] pcs = [0, 2, 4, 5, 5, 7, 7, 9, 11];
        for (int k = 0; k < sol.Length; k++)
        {
            var w = sol[k];
            if (!l.StartsWith(w, StringComparison.Ordinal) || l.Length == w.Length || l[w.Length] != ' ') continue;
            var rest = l[(w.Length + 1)..];
            int acc = 0;
            if (rest.StartsWith("thang ", StringComparison.Ordinal)) { acc = 1; rest = rest[6..]; }
            else if (rest.StartsWith("giang ", StringComparison.Ordinal)) { acc = -1; rest = rest[6..]; }
            if (rest == "thu") { root = ((pcs[k] + acc) % 12 + 12) % 12; minor = true; return true; }
            if (rest == "truong") { root = ((pcs[k] + acc) % 12 + 12) % 12; minor = false; return true; }
            return false;
        }
        int[] baseP = [9, 11, 0, 2, 4, 5, 7];
        char L = char.ToUpperInvariant(s[0]);
        if (L < 'A' || L > 'G') return false;
        int pc = baseP[L - 'A'];
        int i = 1;
        if (i < s.Length && s[i] == '#') { pc++; i++; }
        else if (i < s.Length && s[i] == 'b') { pc--; i++; }
        var r2 = s[i..].TrimStart(' ').ToLowerInvariant();
        if (r2 is "" or "maj" or "major") minor = false;
        else if (r2 is "m" or "min" or "minor") minor = true;
        else return false;
        root = (pc % 12 + 12) % 12;
        return true;
    }

    public static string NormalizeKey(string? name) =>
        ParseKey(name, out var r, out var m) ? KeyName(r, m) : "";

    /// <summary>Chỉ số 0..23 (thứ*12 + gốc), -1 nếu sai.</summary>
    public static int KeyIndex(string? name) =>
        ParseKey(name, out var r, out var m) ? (m ? 12 : 0) + r : -1;
}

/// <summary>Dò liên tục khi âm thanh đang phát: thêm mẫu dần, cứ vài giây dò lại, dừng khi ổn định.</summary>
public sealed class LiveKeyDetector(int sampleRate)
{
    public double MinSeconds = 30;
    public double MaxSeconds = 75;
    public double PeriodSeconds = 5;
    public int SameCount = 3;
    public double MinConfidence = 0.5;

    readonly List<float> _buf = new(sampleRate * 80);
    readonly List<float> _wait = new(sampleRate / 10 + 1);
    readonly List<string> _history = [];
    double _last;

    public int SampleRate { get; } = sampleRate;
    public KeyDetector.Result Current { get; private set; } = new();
    public double AudibleSeconds => SampleRate > 0 ? (double)_buf.Count / SampleRate : 0;
    public bool TimeUp => AudibleSeconds >= MaxSeconds;

    public bool Stable
    {
        get
        {
            if (AudibleSeconds < MinSeconds || !Current.Ok || Current.Confidence < MinConfidence) return false;
            if (_history.Count < SameCount) return false;
            for (int i = _history.Count - SameCount; i < _history.Count; i++)
                if (_history[i] != Current.Key) return false;
            return true;
        }
    }

    public KeyDetector.Result DetectNow() =>
        KeyDetector.Detect(_buf.ToArray(), SampleRate, new KeyDetector.Options { MaxSeconds = 0 });

    /// <summary>Thêm mẫu mono; đoạn im lặng (dưới -80 dB) tự bỏ qua. Trả true khi vừa dò lại.</summary>
    public bool Add(ReadOnlySpan<float> mono)
    {
        if (SampleRate < 8000) return false;
        int block = SampleRate / 10;
        bool fresh = false;
        int i = 0;
        while (i < mono.Length)
        {
            if (TimeUp) break;
            int take = Math.Min(mono.Length - i, block - _wait.Count);
            for (int k = 0; k < take; k++) _wait.Add(mono[i + k]);
            i += take;
            if (_wait.Count < block) break;
            double e = 0;
            foreach (var v in _wait) e += (double)v * v;
            if (Math.Sqrt(e / _wait.Count) > 1e-4) _buf.AddRange(_wait);
            _wait.Clear();
            double g = AudibleSeconds;
            if (g >= Math.Min(10.0, MinSeconds) && g - _last >= PeriodSeconds)
            {
                _last = g;
                Current = DetectNow();
                if (Current.Ok) _history.Add(Current.Key);
                fresh = true;
            }
        }
        return fresh;
    }
}
