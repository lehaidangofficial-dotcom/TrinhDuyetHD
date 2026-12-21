package com.hongdangstudio.trinhduyethd.core

import kotlin.math.max

/** Đối chiếu máy dò + tiêu đề + kho tông để chọn tông (theo bản Windows, TongDecision.cs). */
object TongDecision {
    class Outcome {
        var ok = false
        var key = ""
        var keyVi = ""
        var reason = ""
        var message = ""
        var confidence = 0.0
        var bpm = 0.0
    }

    private fun relative(k: Int) = if (k < 12) 12 + (k + 9) % 12 else (k - 12 + 3) % 12

    private fun name(k: Int) = KeyDetector.keyName(k % 12, k >= 12)

    fun decide(d: KeyDetector.Result, td: YouTubeTitle.TitleKeys, web: TongApi.Lookup?): Outcome {
        val kq = Outcome().apply { bpm = d.bpm }
        val title = listOf(td.key, td.keyMale, td.keyFemale).map { KeyDetector.keyIndex(it) }.filter { it >= 0 }
        val webK = ArrayList<Int>()
        var webVerified = false
        if (web != null && web.found) {
            webVerified = web.verified
            for (s in listOf(web.key, web.keyMale, web.keyFemale)) {
                val k = KeyDetector.keyIndex(s)
                if (k >= 0) webK.add(k)
            }
        }

        if (!d.ok) {
            val k = title.firstOrNull() ?: webK.firstOrNull() ?: -1
            if (k < 0) { kq.message = d.message; return kq }
            kq.ok = true
            kq.key = name(k)
            kq.keyVi = KeyDetector.keyNameVi(k % 12, k >= 12)
            kq.confidence = if (title.isNotEmpty()) 0.6 else if (webVerified) 0.6 else 0.4
            kq.reason = if (title.isNotEmpty()) "Lấy theo tông ghi trên tiêu đề video (máy chưa nghe được)." else "Lấy theo tông trên web (máy chưa nghe được)."
            if (web != null && web.bpm > 0) kq.bpm = web.bpm.toDouble()
            kq.message = d.message
            return kq
        }

        val score = DoubleArray(24) { -1.0 }
        for (u in d.top) {
            val k = KeyDetector.keyIndex(u.key)
            if (k >= 0) score[k] = u.score
        }
        val may = KeyDetector.keyIndex(d.key)
        score[may] = max(score[may], if (d.top.isEmpty()) 0.0 else d.top[0].score)
        val total = DoubleArray(24) { k ->
            score[k] + (if (k in title) 0.08 else 0.0) + (if (k in webK) (if (webVerified) 0.03 else 0.015) else 0.0)
        }
        var chon = may
        for (k in 0 until 24) if (total[k] > total[chon] + 1e-9) chon = k
        if (chon !in title && relative(chon) in title) chon = relative(chon)

        var conf = d.confidence
        var cach: String
        if (chon in title) {
            conf = max(conf, if (chon == may) 0.95 else 0.85)
            cach = if (chon == may) "Máy dò ra ${name(chon)}, khớp với tông ghi trên tiêu đề video."
            else "Máy dò nghiêng về ${d.key}, tiêu đề video ghi ${name(chon)} (cùng bộ nốt), chọn theo tiêu đề."
        } else if (title.isNotEmpty()) {
            conf *= 0.7
            cach = "Máy dò ra ${name(chon)}, khác tông ghi trên tiêu đề (${td.main}): video có thể đã nâng/hạ tông, chọn theo máy dò."
        } else {
            cach = "Máy dò ra ${name(chon)}."
        }
        if (chon in webK) {
            if (chon == may || chon in title) conf = max(conf, if (webVerified) 0.9 else 0.8)
            cach += " Trùng với tông trên web."
        } else if (webK.isNotEmpty()) {
            cach += " Web ghi ${web!!.key} (bài gốc, video này có thể khác tông)."
        }
        if (d.segments >= 2 && d.agreement < 0.6) cach += " Các đoạn trong bài chưa đồng ý hẳn với nhau."

        kq.ok = true
        kq.key = name(chon)
        kq.keyVi = KeyDetector.keyNameVi(chon % 12, chon >= 12)
        kq.confidence = Math.rint(conf.coerceIn(0.0, 1.0) * 100.0) / 100.0
        kq.reason = cach
        if (kq.bpm <= 0 && web != null && web.found && web.bpm > 0) kq.bpm = web.bpm.toDouble()
        return kq
    }
}
