package com.hongdangstudio.trinhduyethd

import android.app.Application
import android.content.Context
import android.content.SharedPreferences
import androidx.appcompat.app.AppCompatDelegate
import com.hongdangstudio.trinhduyethd.core.MiniJson
import com.hongdangstudio.trinhduyethd.core.TongApi

class HdApp : Application() {
    override fun onCreate() {
        super.onCreate()
        Prefs.init(this)
        AppCompatDelegate.setDefaultNightMode(
            if (Prefs.dark) AppCompatDelegate.MODE_NIGHT_YES else AppCompatDelegate.MODE_NIGHT_NO,
        )
        TongApi.userAgent = "HDBrowserAndroid/${BuildConfig.VERSION_NAME}"
        AdBlock.start(this)
    }
}

/** Cài đặt của trình duyệt (giống AppSettings bản Windows). */
object Prefs {
    private lateinit var sp: SharedPreferences

    fun init(c: Context) {
        sp = c.getSharedPreferences("hd", Context.MODE_PRIVATE)
    }

    var dark: Boolean
        get() = sp.getBoolean("dark", true)
        set(v) = sp.edit().putBoolean("dark", v).apply()

    var adBlock: Boolean
        get() = sp.getBoolean("adblock", true)
        set(v) = sp.edit().putBoolean("adblock", v).apply()

    /** Tab nền không dùng quá số phút này thì ngủ. 0: không bao giờ. */
    var sleepMinutes: Int
        get() = sp.getString("sleep", "10")?.toIntOrNull() ?: 10
        set(v) = sp.edit().putString("sleep", v.toString()).apply()

    var restoreTabs: Boolean
        get() = sp.getBoolean("restore", true)
        set(v) = sp.edit().putBoolean("restore", v).apply()

    var aiService: String
        get() = sp.getString("ai", "chatgpt") ?: "chatgpt"
        set(v) = sp.edit().putString("ai", v).apply()

    var lastUpdateCheck: Long
        get() = sp.getLong("lastUpdate", 0)
        set(v) = sp.edit().putLong("lastUpdate", v).apply()

    var skippedVersion: String
        get() = sp.getString("skipVer", "") ?: ""
        set(v) = sp.edit().putString("skipVer", v).apply()

    var adListDate: Long
        get() = sp.getLong("adListDate", 0)
        set(v) = sp.edit().putLong("adListDate", v).apply()

    /** Các tab đang mở (không gồm tab ẩn danh) để mở lại lần sau. */
    fun saveSession(urls: List<String>, active: Int) {
        sp.edit().putString("session", MiniJson.write(mapOf("urls" to urls, "active" to active))).apply()
    }

    fun loadSession(): Pair<List<String>, Int> {
        return try {
            val o = MiniJson.parse(sp.getString("session", "") ?: "") as? Map<*, *> ?: return emptyList<String>() to 0
            val urls = (o["urls"] as? List<*>)?.mapNotNull { it as? String }?.filter { it.startsWith("https://") || it.startsWith("http://") } ?: emptyList()
            urls.take(40) to ((o["active"] as? Double)?.toInt() ?: 0)
        } catch (_: Exception) {
            emptyList<String>() to 0
        }
    }

    val raw: SharedPreferences get() = sp
}
