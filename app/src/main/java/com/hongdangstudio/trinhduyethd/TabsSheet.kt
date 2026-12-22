package com.hongdangstudio.trinhduyethd

import android.view.LayoutInflater
import android.view.ViewGroup
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import com.google.android.material.bottomsheet.BottomSheetBehavior
import com.google.android.material.bottomsheet.BottomSheetDialog
import com.hongdangstudio.trinhduyethd.databinding.ItemTabBinding
import com.hongdangstudio.trinhduyethd.databinding.SheetTabsBinding

/** Danh sách tab: bấm để chuyển, nút × để đóng, thêm tab thường / tab ẩn danh. */
class TabsSheet(private val a: MainActivity) {
    private val dlg = BottomSheetDialog(a)
    private val v = SheetTabsBinding.inflate(LayoutInflater.from(a))

    fun show() {
        v.list.layoutManager = LinearLayoutManager(a)
        val adapter = Adapter()
        v.list.adapter = adapter
        updateHeading()
        v.btnNewTab.setOnClickListener { dlg.dismiss(); a.newTab(null, false) }
        v.btnIncognito.setOnClickListener { dlg.dismiss(); a.newTab(null, true) }
        dlg.setContentView(v.root)
        dlg.behavior.state = BottomSheetBehavior.STATE_EXPANDED
        dlg.behavior.skipCollapsed = true
        dlg.show()
        val idx = a.tabs.indexOf(a.active)
        if (idx >= 0) v.list.scrollToPosition(idx)
    }

    private fun updateHeading() {
        val n = a.tabs.size
        val sleeping = a.tabs.count { it.sleeping }
        v.heading.text = if (sleeping > 0) "$n tab · $sleeping đang ngủ" else "$n tab"
    }

    inner class Holder(val vb: ItemTabBinding) : RecyclerView.ViewHolder(vb.root)

    inner class Adapter : RecyclerView.Adapter<Holder>() {
        override fun onCreateViewHolder(parent: ViewGroup, viewType: Int) =
            Holder(ItemTabBinding.inflate(LayoutInflater.from(parent.context), parent, false))

        override fun getItemCount() = a.tabs.size

        override fun onBindViewHolder(h: Holder, position: Int) {
            val t = a.tabs[position]
            val newTab = WebSetup.isNewTab(t.url) || t.url.isEmpty()
            val title = when {
                newTab -> if (t.incognito) "Tab ẩn danh mới" else "Tab mới"
                t.title.isNotBlank() && !t.title.startsWith("http") -> t.title
                else -> t.url.removePrefix("https://").removePrefix("http://")
            }
            h.vb.title.text = (if (t.incognito) "🕶 " else "") + title
            val host = if (newTab) "" else (android.net.Uri.parse(t.url).host ?: "").removePrefix("www.")
            h.vb.sub.text = listOf(host, if (t.sleeping) "đang ngủ" else "").filter { it.isNotEmpty() }.joinToString(" · ")
            val dp = a.resources.displayMetrics.density
            h.vb.root.background = android.graphics.drawable.GradientDrawable().apply {
                cornerRadius = 14 * dp
                setColor(androidx.core.content.ContextCompat.getColor(a, R.color.field_bg))
                if (t === a.active) setStroke((2 * dp).toInt(), androidx.core.content.ContextCompat.getColor(a, R.color.accent1))
            }
            h.vb.root.setOnClickListener {
                dlg.dismiss()
                a.activate(t)
            }
            h.vb.close.setOnClickListener {
                val p = h.bindingAdapterPosition
                if (p == RecyclerView.NO_POSITION) return@setOnClickListener
                a.closeTab(a.tabs.getOrNull(p) ?: return@setOnClickListener)
                notifyDataSetChanged()
                updateHeading()
            }
        }
    }
}
