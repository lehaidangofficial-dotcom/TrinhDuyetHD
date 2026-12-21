package com.hongdangstudio.trinhduyethd

import android.os.Bundle
import android.webkit.CookieManager
import android.webkit.WebStorage
import android.webkit.WebView
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.appcompat.app.AppCompatDelegate
import androidx.preference.ListPreference
import androidx.preference.Preference
import androidx.preference.PreferenceCategory
import androidx.preference.PreferenceFragmentCompat
import androidx.preference.SwitchPreferenceCompat
import java.text.DateFormat
import java.util.Date

class SettingsActivity : AppCompatActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_settings)
        supportActionBar?.setDisplayHomeAsUpEnabled(true)
        if (savedInstanceState == null)
            supportFragmentManager.beginTransaction().replace(R.id.settingsHost, Fragment()).commit()
    }

    override fun onSupportNavigateUp(): Boolean {
        finish()
        return true
    }

    class Fragment : PreferenceFragmentCompat() {
        override fun onCreatePreferences(savedInstanceState: Bundle?, rootKey: String?) {
            preferenceManager.sharedPreferencesName = "hd"
            val ctx = preferenceManager.context
            val screen = preferenceManager.createPreferenceScreen(ctx)
            preferenceScreen = screen

            val look = PreferenceCategory(ctx).apply { title = "Giao diện" }
            screen.addPreference(look)
            look.addPreference(SwitchPreferenceCompat(ctx).apply {
                key = "dark"; title = "Giao diện tối"; setDefaultValue(true)
                setOnPreferenceChangeListener { _, v ->
                    AppCompatDelegate.setDefaultNightMode(if (v == true) AppCompatDelegate.MODE_NIGHT_YES else AppCompatDelegate.MODE_NIGHT_NO)
                    true
                }
            })

            val ads = PreferenceCategory(ctx).apply { title = "Chặn quảng cáo" }
            screen.addPreference(ads)
            ads.addPreference(SwitchPreferenceCompat(ctx).apply {
                key = "adblock"; title = "Chặn quảng cáo và trình theo dõi"
                summary = "ABPVN, EasyList, EasyPrivacy, chặn cửa sổ bật lên, quảng cáo YouTube"
                setDefaultValue(true)
            })
            val lists = Preference(ctx).apply {
                title = "Cập nhật danh sách chặn"
                summary = listSummary()
                setOnPreferenceClickListener { p ->
                    p.summary = "Đang tải danh sách…"
                    AdBlock.refreshAsync { n ->
                        activity?.runOnUiThread {
                            p.summary = if (n < 0) "Chưa tải được (mạng?). " + listSummary() else listSummary()
                        }
                    }
                    true
                }
            }
            ads.addPreference(lists)

            val perf = PreferenceCategory(ctx).apply { title = "Hiệu năng" }
            screen.addPreference(perf)
            perf.addPreference(ListPreference(ctx).apply {
                key = "sleep"; title = "Cho tab nền ngủ sau"
                entries = arrayOf("5 phút", "10 phút", "30 phút", "1 giờ", "Không bao giờ")
                entryValues = arrayOf("5", "10", "30", "60", "0")
                setDefaultValue("10")
                summaryProvider = ListPreference.SimpleSummaryProvider.getInstance()
            })
            perf.addPreference(SwitchPreferenceCompat(ctx).apply {
                key = "restore"; title = "Mở lại các tab của lần trước"; setDefaultValue(true)
            })

            val data = PreferenceCategory(ctx).apply { title = "Dữ liệu" }
            screen.addPreference(data)
            data.addPreference(Preference(ctx).apply {
                title = "Xoá dữ liệu duyệt web"
                summary = "Cookie (đăng xuất các trang), bộ nhớ đệm, dữ liệu trang"
                setOnPreferenceClickListener {
                    AlertDialog.Builder(ctx)
                        .setTitle("Xoá dữ liệu duyệt web?")
                        .setMessage("Anh sẽ bị đăng xuất khỏi các trang (cả ChatGPT, Gemini, Claude trong thanh AI). File đã tải về vẫn giữ.")
                        .setPositiveButton("Xoá") { _, _ ->
                            CookieManager.getInstance().removeAllCookies(null)
                            CookieManager.getInstance().flush()
                            WebStorage.getInstance().deleteAllData()
                            WebView(ctx).apply { clearCache(true); destroy() }
                            Toast.makeText(ctx, "Đã xoá dữ liệu duyệt web", Toast.LENGTH_SHORT).show()
                        }
                        .setNegativeButton("Huỷ", null)
                        .show()
                    true
                }
            })

            val about = PreferenceCategory(ctx).apply { title = "Thông tin" }
            screen.addPreference(about)
            about.addPreference(Preference(ctx).apply {
                title = "Kiểm tra bản mới"
                summary = "Đang dùng bản ${BuildConfig.VERSION_NAME}"
                setOnPreferenceClickListener {
                    (activity as? AppCompatActivity)?.let { Updater.check(it, manual = true) }
                    true
                }
            })
            about.addPreference(Preference(ctx).apply {
                title = "Trình duyệt HD"
                summary = "Tác giả Lê Hải Đăng · Hồng Đăng Studio · Giấy phép MIT"
                isSelectable = false
            })
        }

        private fun listSummary(): String {
            val f = AdBlock.filter
            val date = Prefs.adListDate
            val at = if (date > 0) "cập nhật " + DateFormat.getDateInstance(DateFormat.SHORT).format(Date(date)) else "đang dùng bản gốc kèm app"
            return "${f.domainCount} tên miền, ${f.cosmeticCount} quy tắc ẩn khung · $at"
        }
    }
}
