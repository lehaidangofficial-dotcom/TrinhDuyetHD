package com.hongdangstudio.trinhduyethd.core

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.ceil
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.floor
import kotlin.math.ln
import kotlin.math.log2
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

/**
 * Dò tông (và BPM) từ âm thanh mono. Chuyển nguyên thuật toán của bản Windows (KeyDetector.cs,
 * gốc là bộ mã C++ của Hồng Đăng Studio): đỉnh phổ → chroma, bass, hồ sơ tông Krumhansl/Temperley/Aarden,
 * bầu chọn theo đoạn, đếm hợp âm chủ / át, tách cặp trưởng–thứ song song.
 */
object KeyDetector {
    class Options(
        var estimateBpm: Boolean = true,
        var maxSeconds: Double = 240.0,
        var a4: Double = 440.0,
        var bpmMin: Double = 60.0,
        var bpmMax: Double = 200.0,
    )

    data class Candidate(val key: String, val score: Double)

    class Result {
        var ok = false
        var key = ""
        var root = -1
        var minor = false
        var keyVi = ""
        var confidence = 0.0
        var relativeKey = ""
        var bpm = 0.0
        var centsOff = 0.0
        var segments = 0
        var agreement = 1.0
        var secondsAnalyzed = 0.0
        val top = ArrayList<Candidate>()
        var message = ""
    }

    private class Fft(val size: Int) {
        private val cosT = DoubleArray(size / 2)
        private val sinT = DoubleArray(size / 2)
        private val rev = IntArray(size)

        init {
            for (k in 0 until size / 2) {
                cosT[k] = cos(-2.0 * PI * k / size)
                sinT[k] = sin(-2.0 * PI * k / size)
            }
            var bits = 0
            while ((1 shl bits) < size) bits++
            for (i in 0 until size) {
                var r = 0
                for (b in 0 until bits) if ((i and (1 shl b)) != 0) r = r or (1 shl (bits - 1 - b))
                rev[i] = r
            }
        }

        fun run(re: DoubleArray, im: DoubleArray) {
            for (i in 0 until size) {
                val j = rev[i]
                if (i < j) {
                    var t = re[i]; re[i] = re[j]; re[j] = t
                    t = im[i]; im[i] = im[j]; im[j] = t
                }
            }
            var len = 2
            while (len <= size) {
                val half = len / 2
                val step = size / len
                var i = 0
                while (i < size) {
                    for (j in 0 until half) {
                        val wr = cosT[j * step]; val wi = sinT[j * step]
                        val a = i + j; val b = a + half
                        val vr = re[b] * wr - im[b] * wi
                        val vi = re[b] * wi + im[b] * wr
                        val ur = re[a]; val ui = im[a]
                        re[a] = ur + vr; im[a] = ui + vi
                        re[b] = ur - vr; im[b] = ui - vi
                    }
                    i += len
                }
                len = len shl 1
            }
        }
    }

    private fun hann(n: Int) = DoubleArray(n) { 0.5 - 0.5 * cos(2.0 * PI * it / n) }

    private fun spectrum(fft: Fft, win: DoubleArray, x: FloatArray, offset: Int, re: DoubleArray, im: DoubleArray, mag: DoubleArray) {
        val n = fft.size
        for (i in 0 until n) { re[i] = x[offset + i] * win[i]; im[i] = 0.0 }
        fft.run(re, im)
        for (k in 0..n / 2) mag[k] = sqrt(re[k] * re[k] + im[k] * im[k])
    }

    private fun decimate(x: FloatArray, start: Int, n: Int, factor: Int): FloatArray {
        if (factor <= 1) return x.copyOfRange(start, start + n)
        val taps = 16 * factor + 1
        val fc = 0.45 / factor
        val h = DoubleArray(taps)
        val mid = taps / 2
        var sum = 0.0
        for (i in 0 until taps) {
            val t = i - mid
            val sinc = if (t == 0) 2.0 * fc else sin(2.0 * PI * fc * t) / (PI * t)
            val w = 0.42 - 0.5 * cos(2.0 * PI * i / (taps - 1)) + 0.08 * cos(4.0 * PI * i / (taps - 1))
            h[i] = sinc * w
            sum += h[i]
        }
        for (i in 0 until taps) h[i] /= sum
        val out = FloatArray((n + factor - 1) / factor)
        var o = 0
        var c = 0L
        while (c < n) {
            var acc = 0.0
            for (i in 0 until taps) {
                val idx = c + i - mid
                if (idx >= 0 && idx < n) acc += h[i] * x[(start + idx).toInt()]
            }
            out[o++] = acc.toFloat()
            c += factor
        }
        return if (o == out.size) out else out.copyOf(o)
    }

    private val kkMajor = doubleArrayOf(6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88)
    private val kkMinor = doubleArrayOf(6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17)
    private val tempMajor = doubleArrayOf(5.0, 2.0, 3.5, 2.0, 4.5, 4.0, 2.0, 4.5, 2.0, 3.5, 1.5, 4.0)
    private val tempMinor = doubleArrayOf(5.0, 2.0, 3.5, 4.5, 2.0, 4.0, 2.0, 4.5, 3.5, 2.0, 1.5, 4.0)
    private val aardMajor = doubleArrayOf(17.7661, 0.145624, 14.9265, 0.160186, 19.8049, 11.3587, 0.291248, 22.062, 0.145624, 8.15494, 0.232998, 4.95122)
    private val aardMinor = doubleArrayOf(18.2648, 0.737619, 14.0499, 16.8599, 0.702494, 14.4362, 0.702494, 18.6161, 4.56621, 1.93186, 7.37619, 1.75623)

    private fun pearson(a: DoubleArray, ao: Int, b: DoubleArray, n: Int): Double {
        var ma = 0.0; var mb = 0.0
        for (i in 0 until n) { ma += a[ao + i]; mb += b[i] }
        ma /= n; mb /= n
        var sab = 0.0; var saa = 0.0; var sbb = 0.0
        for (i in 0 until n) {
            val da = a[ao + i] - ma; val db = b[i] - mb
            sab += da * db; saa += da * da; sbb += db * db
        }
        if (saa <= 1e-18 || sbb <= 1e-18) return 0.0
        return sab / sqrt(saa * sbb)
    }

    private fun keyScore(c: DoubleArray, co: Int, root: Int, minor: Boolean): Double {
        val profs = if (minor) arrayOf(kkMinor, tempMinor, aardMinor) else arrayOf(kkMajor, tempMajor, aardMajor)
        val rot = DoubleArray(12)
        var s = 0.0
        for (p in profs) {
            for (i in 0 until 12) rot[(i + root) % 12] = p[i]
            s += pearson(c, co, rot, 12)
        }
        return s / 3.0
    }

    private class Peak(val pitch: Double, val amp: Double, val frame: Int)

    /** Làm tròn như Math.Round của .NET (số chẵn gần nhất). */
    private fun roundEven(x: Double) = Math.rint(x)

    private fun roundAway(x: Double) = if (x >= 0) floor(x + 0.5) else -floor(-x + 0.5)

    private fun estimateBpm(all: FloatArray, fs: Double, bpmMin: Double, bpmMax: Double): Double {
        val n = 512; val hop = 128
        val maxLen = (120.0 * fs).toInt()
        val off = if (all.size > maxLen) (all.size - maxLen) / 2 else 0
        val len = min(all.size, maxLen)
        if (len < n * 8) return 0.0
        val fft = Fft(n)
        val win = hann(n)
        val re = DoubleArray(n); val im = DoubleArray(n)
        val mag = DoubleArray(n / 2 + 1)
        val prev = DoubleArray(n / 2 + 1)
        val flux = ArrayList<Double>()
        val kMax = min(n / 2, (8000.0 / fs * n).toInt())
        var pos = 0
        while (pos + n <= len) {
            spectrum(fft, win, all, off + pos, re, im, mag)
            var f = 0.0
            for (k in 1..kMax) {
                val v = ln(1 + 1000.0 * mag[k])
                val d = v - prev[k]
                if (d > 0) f += d
                prev[k] = v
            }
            flux.add(f)
            pos += hop
        }
        if (flux.size < 64) return 0.0
        val fps = fs / hop
        val w = max(1, (fps * 0.25).toInt())
        val on = DoubleArray(flux.size)
        val pre = DoubleArray(flux.size + 1)
        for (i in flux.indices) pre[i + 1] = pre[i] + flux[i]
        for (i in flux.indices) {
            val a = if (i > w) i - w else 0
            val b = min(flux.size, i + w + 1)
            val m = (pre[b] - pre[a]) / (b - a)
            on[i] = max(0.0, flux[i] - m)
        }
        val lagMin = max(1, floor(60.0 * fps / bpmMax).toInt())
        val lagMax = ceil(60.0 * fps / bpmMin).toInt()
        if (lagMax * 4 + 2 >= on.size) return 0.0
        val ac = DoubleArray(lagMax * 4 + 2)
        for (lag in 1 until ac.size) {
            var s = 0.0
            var i = 0
            while (i + lag < on.size) { s += on[i] * on[i + lag]; i++ }
            ac[lag] = s / (on.size - lag)
        }
        var best = -1.0
        var bestLag = 0.0
        for (lag in lagMin..lagMax) {
            val comb = ac[lag] + 0.5 * ac[2 * lag] + 0.33 * ac[3 * lag] + 0.25 * ac[4 * lag]
            val bpm0 = 60.0 * fps / lag
            val oct = log2(bpm0 / 120.0)
            val prior = exp(-0.5 * oct * oct / (0.9 * 0.9))
            val s = comb * prior
            if (s > best) { best = s; bestLag = lag.toDouble() }
        }
        if (best <= 0) return 0.0
        val l = bestLag.toInt()
        if (l > 1 && l + 1 < ac.size) {
            val a = ac[l - 1]; val b = ac[l]; val c = ac[l + 1]
            val den = a - 2 * b + c
            if (abs(den) > 1e-12) {
                val d = 0.5 * (a - c) / den
                if (d > -1 && d < 1) bestLag += d
            }
        }
        val bpm = 60.0 * fps / bestLag
        return roundEven(bpm * 10.0) / 10.0
    }

    private val majNames = arrayOf("C", "C#", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B")
    private val minNames = arrayOf("Cm", "C#m", "Dm", "Ebm", "Em", "Fm", "F#m", "Gm", "G#m", "Am", "Bbm", "Bm")
    private val majVi = arrayOf("Đô", "Đô thăng", "Rê", "Mi giáng", "Mi", "Fa", "Fa thăng", "Son", "La giáng", "La", "Si giáng", "Si")
    private val minVi = arrayOf("Đô", "Đô thăng", "Rê", "Mi giáng", "Mi", "Fa", "Fa thăng", "Son", "Son thăng", "La", "Si giáng", "Si")

    fun keyName(root: Int, minor: Boolean): String {
        val r = ((root % 12) + 12) % 12
        return if (minor) minNames[r] else majNames[r]
    }

    fun keyNameVi(root: Int, minor: Boolean): String {
        val r = ((root % 12) + 12) % 12
        return (if (minor) minVi[r] else majVi[r]) + if (minor) " thứ" else " trưởng"
    }

    fun detect(mono: FloatArray?, sampleRate: Int, opt: Options = Options()): Result {
        val kq = Result()
        if (mono == null || sampleRate < 8000) { kq.message = "Thiếu dữ liệu hoặc sample rate không hợp lệ."; return kq }
        if (mono.size < sampleRate * 3) { kq.message = "Đoạn âm thanh quá ngắn (cần ít nhất 3 giây)."; return kq }
        var start = 0
        var len = mono.size
        if (opt.maxSeconds > 0) {
            val maxLen = (opt.maxSeconds * sampleRate).toInt()
            if (len > maxLen) { start = (mono.size - maxLen) / 2; len = maxLen }
        }
        val factor = max(1, floor(sampleRate / 11025.0 + 0.5).toInt())
        val x = decimate(mono, start, len, factor)
        val fs = sampleRate.toDouble() / factor
        val bigN = if (fs > 16000) 8192 else 4096
        val hop = bigN / 2
        if (x.size < bigN * 2) { kq.message = "Đoạn âm thanh quá ngắn."; return kq }
        val fft = Fft(bigN)
        val win = hann(bigN)
        val re = DoubleArray(bigN); val im = DoubleArray(bigN)
        val mag = DoubleArray(bigN / 2 + 1)
        val fLo = 60.0; val fHi = 2000.0; val fBass = 250.0
        val kLo = max(2, (fLo * bigN / fs).toInt())
        val kHi = min(bigN / 2 - 1, (fHi * bigN / fs).toInt() + 1)
        val peaks = ArrayList<Peak>()
        val frameEnergy = ArrayList<Double>()
        var pos = 0
        while (pos + bigN <= x.size) {
            spectrum(fft, win, x, pos, re, im, mag)
            var mx = 0.0; var en = 0.0
            for (k in kLo..kHi) { mx = max(mx, mag[k]); en += mag[k] * mag[k] }
            val fi = frameEnergy.size
            frameEnergy.add(en)
            if (mx > 1e-9) {
                val thr = mx * 0.01
                for (k in kLo..kHi) {
                    val m0 = mag[k]
                    if (m0 < thr || m0 <= mag[k - 1] || m0 < mag[k + 1]) continue
                    val a = ln(mag[k - 1] + 1e-12); val b = ln(m0 + 1e-12); val c = ln(mag[k + 1] + 1e-12)
                    val den = a - 2 * b + c
                    var d = if (abs(den) > 1e-12) 0.5 * (a - c) / den else 0.0
                    d = d.coerceIn(-0.5, 0.5)
                    val f = (k + d) * fs / bigN
                    if (f < fLo || f > fHi) continue
                    val amp = exp(b - 0.25 * (a - c) * d)
                    peaks.add(Peak(69.0 + 12.0 * log2(f / opt.a4), amp, fi))
                }
            }
            pos += hop
        }
        if (peaks.isEmpty()) { kq.message = "Không thấy nốt nhạc nào (âm thanh im lặng?)."; return kq }
        var cs = 0.0; var sn = 0.0
        for (p in peaks) {
            val frac = p.pitch - floor(p.pitch)
            val w = sqrt(p.amp)
            cs += w * cos(2 * PI * frac)
            sn += w * sin(2 * PI * frac)
        }
        val offset = atan2(sn, cs) / (2 * PI)
        kq.centsOff = roundEven(offset * 1000.0) / 10.0
        val maxEnergy = frameEnergy.max()
        val nf = frameEnergy.size
        val frameChroma = DoubleArray(nf * 12)
        val frameBass = DoubleArray(nf * 12)
        for (p in peaks) {
            val q = p.pitch - offset
            val r = roundAway(q)
            val dist = abs(q - r)
            val w = sqrt(p.amp) * (1.0 - dist)
            val pc = (((r.toLong() % 12) + 12) % 12).toInt()
            frameChroma[p.frame * 12 + pc] += w
            val f = opt.a4 * 2.0.pow((p.pitch - 69.0) / 12.0)
            if (f < fBass) frameBass[p.frame * 12 + pc] += w
        }

        fun sumRange(f0: Int, f1: Int, chroma: DoubleArray, bass: DoubleArray): Double {
            var tongW = 0.0
            chroma.fill(0.0); bass.fill(0.0)
            for (fi in f0 until f1) {
                if (frameEnergy[fi] < maxEnergy * 1e-5) continue
                val wf = (frameEnergy[fi] / maxEnergy).pow(0.25)
                var m1 = 0.0; var m2 = 0.0
                for (i in 0 until 12) { m1 = max(m1, frameChroma[fi * 12 + i]); m2 = max(m2, frameBass[fi * 12 + i]) }
                for (i in 0 until 12) {
                    if (m1 > 0) chroma[i] += wf * frameChroma[fi * 12 + i] / m1
                    if (m2 > 0) bass[i] += wf * frameBass[fi * 12 + i] / m2
                }
                tongW += wf
            }
            return tongW
        }

        fun score24(chroma: DoubleArray, bass: DoubleArray, outp: DoubleArray) {
            val bassSum = bass.sum()
            for (thu in 0 until 2) for (g in 0 until 12) {
                var s = keyScore(chroma, 0, g, thu != 0)
                if (bassSum > 0) s = 0.8 * s + 0.2 * keyScore(bass, 0, g, thu != 0)
                outp[thu * 12 + g] = s
            }
        }

        fun best2(sc: DoubleArray): IntArray {
            var i1 = 0; var i2 = 1
            if (sc[i2] > sc[i1]) { i1 = 1; i2 = 0 }
            for (k in 2 until 24) {
                if (sc[k] > sc[i1]) { i2 = i1; i1 = k } else if (sc[k] > sc[i2]) i2 = k
            }
            return intArrayOf(i1, i2)
        }

        val chromaAll = DoubleArray(12)
        val bassAll = DoubleArray(12)
        val total = DoubleArray(24)
        sumRange(0, nf, chromaAll, bassAll)
        score24(chromaAll, bassAll, total)

        val segFrames = max(8, (12.0 * fs / hop).toInt())
        val votes = DoubleArray(24)
        var voteSum = 0.0
        var soDoan = 0
        if (nf >= segFrames * 2) {
            val c = DoubleArray(12); val bs = DoubleArray(12); val sc = DoubleArray(24)
            var f0 = 0
            while (f0 + segFrames / 2 <= nf) {
                val f1 = min(nf, f0 + segFrames)
                val w = sumRange(f0, f1, c, bs)
                if (w > 0) {
                    score24(c, bs, sc)
                    val (j1, j2) = best2(sc)
                    val v = w * (0.02 + max(0.0, sc[j1] - sc[j2]))
                    votes[j1] += v
                    voteSum += v
                    soDoan++
                }
                f0 += segFrames
            }
        }
        if (voteSum > 0) for (k in 0 until 24) total[k] += 0.1 * votes[k] / voteSum

        val chordTime = DoubleArray(24)
        var chordSum = 0.0
        for (fi in 0 until nf) {
            if (frameEnergy[fi] < maxEnergy * 1e-4) continue
            val co = fi * 12
            var mean = 0.0; var mx = 0.0; var bmx = 0.0
            var bassPc = -1
            for (i in 0 until 12) {
                mean += frameChroma[co + i]
                mx = max(mx, frameChroma[co + i])
                if (frameBass[co + i] > bmx) { bmx = frameBass[co + i]; bassPc = i }
            }
            if (mx <= 0) continue
            mean /= 12.0
            var best = -1
            var bestS = 0.0
            for (q in 0 until 2) for (r in 0 until 12) {
                val s3 = frameChroma[co + r] + frameChroma[co + (r + (if (q != 0) 3 else 4)) % 12] + frameChroma[co + (r + 7) % 12] - 3.0 * mean
                val sc = s3 / mx + (if (r == bassPc) 0.5 else 0.0)
                if (sc > bestS) { bestS = sc; best = q * 12 + r }
            }
            if (best < 0) continue
            val wf = (frameEnergy[fi] / maxEnergy).pow(0.25)
            chordTime[best] += wf
            chordSum += wf
        }
        if (chordSum > 0) {
            for (k in 0 until 24) {
                val g = k % 12
                val thu = k >= 12
                val tonic = chordTime[(if (thu) 12 else 0) + g] / chordSum
                val dom = chordTime[(g + 7) % 12] / chordSum + (if (thu) chordTime[12 + (g + 7) % 12] / chordSum else 0.0)
                total[k] += 0.1 * tonic + 0.03 * dom
            }
        }

        val b1 = best2(total)[0]
        var chosen = b1
        var pairConf = -1.0
        run {
            val maj = if (b1 < 12) b1 else (b1 - 12 + 3) % 12
            val mnr = (maj + 9) % 12
            val iMaj = maj
            val iMin = 12 + mnr
            var cm = 0.0; var bm = 0.0
            for (i in 0 until 12) { cm = max(cm, chromaAll[i]); bm = max(bm, bassAll[i]) }
            fun cC(i: Int) = if (cm > 0) chromaAll[((i % 12) + 12) % 12] / cm else 0.0
            fun bB(i: Int) = if (bm > 0) bassAll[((i % 12) + 12) % 12] / bm else 0.0
            fun ct(idx: Int) = if (chordSum > 0) chordTime[idx] / chordSum else 0.0
            val evMaj = ct(maj) + 0.25 * ct((maj + 7) % 12) + 0.15 * bB(maj)
            val evMin = ct(12 + mnr) + 0.25 * (ct((mnr + 7) % 12) + ct(12 + (mnr + 7) % 12)) + 0.15 * bB(mnr) +
                0.1 * max(0.0, cC(mnr + 11) - 0.5 * cC(mnr + 10))
            val d = evMin - evMaj
            val rel = abs(d) / (evMin + evMaj + 1e-9)
            val theoBang = if (d > 0) iMin else iMaj
            if (abs(d) > 0.04 && (theoBang == b1 || rel > 0.15)) {
                chosen = theoBang
                pairConf = 1.0 - exp(-abs(d) * 12.0)
            } else if (total[iMin] - total[iMaj] > -0.08 && total[iMin] - total[iMaj] < 0.08) {
                val eMaj = bB(maj) + 0.5 * bB(maj + 7) + 0.5 * cC(maj)
                val eMin = bB(mnr) + 0.5 * bB(mnr + 7) + 0.5 * cC(mnr) + max(0.0, cC(mnr + 11) - 0.5 * cC(mnr + 10))
                val diff = (eMin - eMaj) / (eMin + eMaj + 1e-9)
                if (abs(diff) > 0.15) chosen = if (diff > 0) iMin else iMaj
                pairConf = 0.35
            }
            if (chosen != b1) total[chosen] = max(total[chosen], total[b1] + 1e-6)
        }

        // Sắp xếp giảm dần, giữ thứ tự ban đầu khi bằng nhau (như OrderByDescending của .NET).
        val order = (0 until 24).sortedByDescending { total[it] }
        for (k in order) kq.top.add(Candidate(keyName(k % 12, k >= 12), roundEven(total[k] * 1000.0) / 1000.0))
        val bi = order[0]
        kq.root = bi % 12
        kq.minor = bi >= 12
        kq.key = keyName(kq.root, kq.minor)
        kq.keyVi = keyNameVi(kq.root, kq.minor)
        kq.relativeKey = if (kq.minor) keyName(kq.root + 3, false) else keyName(kq.root + 9, true)
        kq.segments = soDoan
        kq.agreement = if (voteSum > 0) roundEven(votes[bi] / voteSum * 100.0) / 100.0 else 1.0
        val gap = total[order[0]] - total[order[1]]
        var conf = (total[bi] / 0.7).coerceIn(0.0, 1.0) * (1.0 - exp(-gap * 25.0))
        if (pairConf >= 0) {
            val relIdx = if (kq.minor) (kq.root + 3) % 12 else 12 + (kq.root + 9) % 12
            var third = -1
            for (k in order) if (k != bi && k != relIdx) { third = k; break }
            val gapSet = if (third >= 0) max(total[order[0]], total[relIdx]) - total[third] else 0.3
            conf = (total[bi] / 0.7).coerceIn(0.0, 1.0) * (1.0 - exp(-gapSet * 25.0)) * pairConf
        }
        if (voteSum > 0) conf *= 0.6 + 0.4 * kq.agreement
        kq.confidence = roundEven(conf.coerceIn(0.0, 1.0) * 100.0) / 100.0
        kq.secondsAnalyzed = x.size / fs
        kq.ok = true
        if (opt.estimateBpm) kq.bpm = estimateBpm(x, fs, opt.bpmMin, opt.bpmMax)
        return kq
    }

    /** Đọc tên tông: "Am", "C#", "Bb major", "La thứ", "Đô thăng trưởng"... */
    fun parseKey(name: String?): Pair<Int, Boolean>? {
        if (name.isNullOrBlank()) return null
        val s = YouTubeTitle.nfc(name).replace('♯', '#').replace('♭', 'b').trim()
        if (s.isEmpty()) return null
        val l = YouTubeTitle.fold(s)
        val sol = arrayOf("do", "re", "mi", "fa", "pha", "sol", "son", "la", "si")
        val pcs = intArrayOf(0, 2, 4, 5, 5, 7, 7, 9, 11)
        for (k in sol.indices) {
            val w = sol[k]
            if (!l.startsWith(w) || l.length == w.length || l[w.length] != ' ') continue
            var rest = l.substring(w.length + 1)
            var acc = 0
            if (rest.startsWith("thang ")) { acc = 1; rest = rest.substring(6) } else if (rest.startsWith("giang ")) { acc = -1; rest = rest.substring(6) }
            val root = ((pcs[k] + acc) % 12 + 12) % 12
            if (rest == "thu") return root to true
            if (rest == "truong") return root to false
            return null
        }
        val baseP = intArrayOf(9, 11, 0, 2, 4, 5, 7)
        val letter = s[0].uppercaseChar()
        if (letter < 'A' || letter > 'G') return null
        var pc = baseP[letter - 'A']
        var i = 1
        if (i < s.length && s[i] == '#') { pc++; i++ } else if (i < s.length && s[i] == 'b') { pc--; i++ }
        val r2 = s.substring(i).trimStart(' ').lowercase()
        val minor = when (r2) {
            "", "maj", "major" -> false
            "m", "min", "minor" -> true
            else -> return null
        }
        return ((pc % 12 + 12) % 12) to minor
    }

    fun normalizeKey(name: String?): String = parseKey(name)?.let { keyName(it.first, it.second) } ?: ""

    fun keyIndex(name: String?): Int = parseKey(name)?.let { (if (it.second) 12 else 0) + it.first } ?: -1
}

/** Dò tông dần khi đang nghe: cứ 5 giây có tiếng thì dò lại; đủ 30 giây và 3 lần liền cùng kết quả thì dừng. */
class LiveKeyDetector(val sampleRate: Int) {
    var minSeconds = 30.0
    var maxSeconds = 75.0
    var periodSeconds = 5.0
    var sameCount = 3
    var minConfidence = 0.5

    private var buf = FloatArray(max(1, sampleRate) * 80)
    private var count = 0
    private val wait = FloatArray(max(1, sampleRate / 10))
    private var waitN = 0
    private val history = ArrayList<String>()
    private var last = 0.0

    var current: KeyDetector.Result = KeyDetector.Result()
        private set

    val audibleSeconds: Double get() = if (sampleRate > 0) count.toDouble() / sampleRate else 0.0
    val timeUp: Boolean get() = audibleSeconds >= maxSeconds

    val stable: Boolean
        get() {
            if (audibleSeconds < minSeconds || !current.ok || current.confidence < minConfidence) return false
            if (history.size < sameCount) return false
            for (i in history.size - sameCount until history.size) if (history[i] != current.key) return false
            return true
        }

    fun detectNow(): KeyDetector.Result =
        KeyDetector.detect(buf.copyOf(count), sampleRate, KeyDetector.Options(maxSeconds = 0.0))

    private fun append(src: FloatArray, n: Int) {
        if (count + n > buf.size) buf = buf.copyOf(max(buf.size * 2, count + n))
        System.arraycopy(src, 0, buf, count, n)
        count += n
    }

    /** Thêm mẫu mới; trả true khi vừa dò lại. */
    fun add(mono: FloatArray): Boolean {
        if (sampleRate < 8000) return false
        val block = sampleRate / 10
        var fresh = false
        var i = 0
        while (i < mono.size) {
            if (timeUp) break
            val take = min(mono.size - i, block - waitN)
            System.arraycopy(mono, i, wait, waitN, take)
            waitN += take
            i += take
            if (waitN < block) break
            var e = 0.0
            for (k in 0 until waitN) e += wait[k].toDouble() * wait[k]
            if (sqrt(e / waitN) > 1e-4) append(wait, waitN)
            waitN = 0
            val g = audibleSeconds
            if (g >= min(10.0, minSeconds) && g - last >= periodSeconds) {
                last = g
                current = detectNow()
                if (current.ok) history.add(current.key)
                fresh = true
            }
        }
        return fresh
    }
}
