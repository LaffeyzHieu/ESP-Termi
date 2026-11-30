package com.jvme.espremote

import android.content.ContentResolver
import android.net.Uri
import android.provider.OpenableColumns
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import org.json.JSONArray
import org.json.JSONObject

data class EditFile(val path: String, val content: String)

/**
 * Trang thai "tab Code": 1 sketch nhieu file (.ino + .h/.cpp) dang sua tren dien thoai.
 * Doc/luu qua PC bang tin sketch.get / sketch.save (xem Hub.cs ben PC).
 */
class SketchEditor(private val send: (JSONObject) -> Unit) {
    var name by mutableStateOf("")
        private set
    val files = mutableStateListOf<EditFile>()
    var index by mutableIntStateOf(0)
    var dirty by mutableStateOf(false)
        private set
    var message by mutableStateOf("Chọn sketch để mở, hoặc tạo mới / nhập file")
        private set
    var busy by mutableStateOf(false)
        private set

    val current: EditFile? get() = files.getOrNull(index)
    val mainPath get() = "$name.ino"

    companion object {
        private val NAME_RX = Regex("^[A-Za-z0-9][A-Za-z0-9_\\-]{0,62}$")
        private val EXTS = setOf("ino", "h", "hpp", "c", "cpp")
        fun validName(n: String) = NAME_RX.matches(n)
        fun validFile(p: String) = Regex("^[A-Za-z0-9_\\-][A-Za-z0-9_\\-.]{0,99}(/[A-Za-z0-9_\\-][A-Za-z0-9_\\-.]{0,99}){0,2}$").matches(p) &&
            !p.contains("..") && p.substringAfterLast('.', "").lowercase() in EXTS
        /** Ten file tu bo nho may (vd "Blink (1).ino") -> bo ky tu la. */
        fun sanitize(n: String) = n.replace(Regex("[^A-Za-z0-9_.\\-]"), "_").trimStart('.', '_').ifEmpty { "file.h" }
    }

    fun open(sketch: String) {
        busy = true
        message = "Đang tải $sketch…"
        send(JSONObject().put("t", "sketch.get").put("name", sketch))
    }

    fun newSketch(n: String): String? {
        if (!validName(n)) return "Tên chỉ gồm chữ, số, _ và - (không dấu, không cách)"
        name = n
        files.clear()
        files.add(EditFile("$n.ino", "void setup() {\n  Serial.begin(115200);\n}\n\nvoid loop() {\n}\n"))
        index = 0
        dirty = true
        message = "Sketch mới, chưa lưu lên PC"
        return null
    }

    fun addFile(p: String): String? {
        if (name.isEmpty()) return "Mở hoặc tạo sketch trước đã"
        if (!validFile(p)) return "Tên file: chữ/số/_/-, đuôi .h .hpp .c .cpp .ino"
        if (files.any { it.path.equals(p, ignoreCase = true) }) return "Đã có file $p"
        val guard = if (p.endsWith(".h") || p.endsWith(".hpp")) "#pragma once\n\n" else ""
        files.add(EditFile(p, guard))
        index = files.lastIndex
        dirty = true
        return null
    }

    fun removeCurrent(): String? {
        val f = current ?: return null
        if (f.path == mainPath) return "Không xoá được file chính $mainPath"
        files.removeAt(index)
        index = 0
        dirty = true
        return null
    }

    fun edit(text: String) {
        val f = current ?: return
        if (f.content == text) return
        files[index] = f.copy(content = text)
        dirty = true
    }

    /** Nhap file tu bo nho dien thoai. Editor dang trong + co .ino -> ten sketch lay theo file .ino. */
    fun import(cr: ContentResolver, uris: List<Uri>) {
        val read = uris.mapNotNull { uri ->
            val display = cr.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                if (it.moveToFirst()) it.getString(0) else null
            } ?: return@mapNotNull null
            val text = cr.openInputStream(uri)?.use { it.readBytes().toString(Charsets.UTF_8) } ?: return@mapNotNull null
            EditFile(sanitize(display), text)
        }
        if (read.isEmpty()) return
        if (name.isEmpty()) {
            val ino = read.firstOrNull { it.path.endsWith(".ino") }
                ?: run { message = "Sketch đang trống: chọn kèm 1 file .ino"; return }
            name = ino.path.removeSuffix(".ino").let { if (validName(it)) it else "Imported" }
            files.clear()
        }
        val skipped = mutableListOf<String>()
        for (f in read) {
            // .ino trung ten thu muc la file chinh; cac file .ino khac Arduino van ghep vao duoc.
            val path = if (f.path.endsWith(".ino") && files.none { it.path == mainPath }) mainPath else f.path
            if (!validFile(path)) { skipped += f.path; continue }
            val i = files.indexOfFirst { it.path.equals(path, ignoreCase = true) }
            if (i >= 0) files[i] = EditFile(path, f.content) else files.add(EditFile(path, f.content))
        }
        files.sortBy { if (it.path == mainPath) "" else it.path.lowercase() }
        index = 0
        dirty = true
        message = "Đã nhập ${read.size - skipped.size} file" + if (skipped.isNotEmpty()) " (bỏ qua: ${skipped.joinToString()})" else ""
    }

    fun save(upload: Boolean) {
        if (name.isEmpty()) { message = "Chưa có sketch để lưu"; return }
        val arr = JSONArray()
        files.forEach { arr.put(JSONObject().put("path", it.path).put("content", it.content)) }
        busy = true
        pendingUpload = upload
        message = if (upload) "Đang lưu rồi nạp…" else "Đang lưu…"
        send(JSONObject().put("t", "sketch.save").put("name", name).put("files", arr).put("upload", upload))
    }

    /** Tra loi tu PC. Tra ve true neu vua luu + bat dau nap (de UI chuyen sang tab log). */
    fun onReply(m: JSONObject): Boolean {
        busy = false
        val ok = m.optBoolean("ok")
        when (m.optString("t")) {
            "sketch" -> {
                if (!ok) { message = m.optString("error"); return false }
                name = m.optString("name")
                files.clear()
                val arr = m.optJSONArray("files") ?: JSONArray()
                for (i in 0 until arr.length()) arr.getJSONObject(i).let { files.add(EditFile(it.optString("path"), it.optString("content"))) }
                index = 0
                dirty = false
                message = "Đã mở $name (${files.size} file)"
            }
            "sketch.saved" -> {
                if (!ok) { message = "Lỗi: " + m.optString("error"); return false }
                dirty = false
                message = "Đã lưu $name lên PC"
                return pendingUpload.also { pendingUpload = false }
            }
            else -> message = "Lỗi: " + m.optString("error") // "sketch.xxx.error" tu PC
        }
        return false
    }

    private var pendingUpload = false
}
