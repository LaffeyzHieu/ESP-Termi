package com.jvme.espremote

import android.content.ContentResolver
import android.net.Uri
import android.provider.OpenableColumns
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import org.json.JSONArray
import org.json.JSONObject

data class EditFile(val path: String, val content: String)

/** 1 loi / canh bao compile, gan vao file + dong (1-based) trong sketch. */
data class Diag(val file: String, val line: Int, val col: Int, val error: Boolean, val msg: String)

/**
 * Trang thai "tab Code": 1 sketch nhieu file (.ino + .h/.cpp) dang sua tren dien thoai.
 * Doc/luu qua PC bang tin sketch.get / sketch.save; loi compile ve bang diag (xem Hub.cs ben PC).
 */
class SketchEditor(private val send: (JSONObject) -> Unit) {
    var name by mutableStateOf("")
        private set
    val files = mutableStateListOf<EditFile>()
    var index by mutableIntStateOf(0)
        private set
    /** Noi dung + con tro cua file dang mo. */
    var value by mutableStateOf(TextFieldValue(""))
        private set
    var suggestions by mutableStateOf(listOf<Suggestion>())
        private set
    var dirty by mutableStateOf(false)
        private set
    var message by mutableStateOf("Chọn sketch để mở, hoặc tạo mới / nhập file")
        private set
    var busy by mutableStateOf(false)
        private set
    /** FQBN rieng cua sketch (sketch.yaml tren PC); null = dung board mac dinh cua PC. */
    var board by mutableStateOf<String?>(null)

    val diags = mutableStateListOf<Diag>()
    /** Moi lan tang -> Editor cuon toi dong scrollLine (1-based). */
    var scrollTick by mutableIntStateOf(0)
        private set
    var scrollLine = 1
        private set

    val current: EditFile? get() = files.getOrNull(index)
    val mainPath get() = "$name.ino"
    fun diagsFor(path: String) = diags.filter { it.file == path }

    companion object {
        private val NAME_RX = Regex("^[A-Za-z0-9][A-Za-z0-9_\\-]{0,62}$")
        private val EXTS = setOf("ino", "h", "hpp", "c", "cpp")
        fun validName(n: String) = NAME_RX.matches(n)
        fun validFile(p: String) = Regex("^[A-Za-z0-9_\\-][A-Za-z0-9_\\-.]{0,99}(/[A-Za-z0-9_\\-][A-Za-z0-9_\\-.]{0,99}){0,2}$").matches(p) &&
            !p.contains("..") && p.substringAfterLast('.', "").lowercase() in EXTS
        /** Ten file tu bo nho may (vd "Blink (1).ino") -> bo ky tu la. */
        fun sanitize(n: String) = n.replace(Regex("[^A-Za-z0-9_.\\-]"), "_").trimStart('.', '_').ifEmpty { "file.h" }
    }

    fun select(i: Int) {
        if (i !in files.indices) return
        index = i
        value = TextFieldValue(files[i].content)
        suggestions = emptyList()
    }

    // ---------- Go phim ----------

    /** Moi thay doi tu o soan code (ban phim) di qua day: bat SPACE de ap dung goi y, Enter thut le... */
    fun onValueChange(new: TextFieldValue) {
        val old = value
        val typed = singleInsert(old, new)
        if (typed == ' ') suggestions.firstOrNull { it.onSpace }?.let { apply(it, old); return }
        var v = new
        if (typed != null) Completion.afterType(old, new, typed)?.let { v = it }
        commit(v, typed)
    }

    /** Thanh phim tat: chen text tai con tro (thay vung dang chon). */
    fun insert(s: String) {
        val v = value
        val a = v.selection.min; val b = v.selection.max
        val nv = TextFieldValue(v.text.substring(0, a) + s + v.text.substring(b), TextRange(a + s.length))
        if (s.length == 1) onValueChange(nv) else commit(nv, null)
    }

    fun moveCursor(delta: Int) {
        val p = (value.selection.start + delta).coerceIn(0, value.text.length)
        value = value.copy(selection = TextRange(p))
        suggestions = emptyList()
    }

    fun apply(s: Suggestion, base: TextFieldValue = value) = commit(s.apply(base), null)

    private fun commit(v: TextFieldValue, typed: Char?) {
        value = v
        suggestions = Completion.suggest(v, typed)
        val f = current ?: return
        if (f.content != v.text) {
            files[index] = f.copy(content = v.text)
            dirty = true
        }
    }

    /** Neu new = old + dung 1 ky tu chen tai con tro -> tra ve ky tu do (de biet nguoi dung vua go gi). */
    private fun singleInsert(old: TextFieldValue, new: TextFieldValue): Char? {
        if (!old.selection.collapsed || new.text.length != old.text.length + 1) return null
        val c = old.selection.start
        if (new.selection.start != c + 1) return null
        if (!new.text.startsWith(old.text.substring(0, c)) || !new.text.endsWith(old.text.substring(c))) return null
        return new.text[c]
    }

    // ---------- Loi compile ----------

    /** Loi cua moi sketch (ke ca sketch chua mo): mo app lai, PC gui lich su -> mo sketch la thay loi ngay. */
    private val bySketch = mutableMapOf<String, MutableList<Diag>>()

    private fun showDiagsOf(sketch: String) {
        diags.clear()
        bySketch[sketch]?.let { diags.addAll(it) }
    }

    fun onDiagClear(sketch: String) {
        bySketch[sketch] = mutableListOf()
        if (sketch == name) diags.clear()
    }

    fun onDiag(m: JSONObject) {
        val sketch = m.optString("sketch")
        val d = Diag(m.optString("file"), m.optInt("line", 1), m.optInt("col", 1), m.optString("sev") != "warning", m.optString("msg"))
        bySketch.getOrPut(sketch) { mutableListOf() }.add(d)
        if (sketch == name) diags.add(d)
    }

    /** Tra ve true neu co loi trong sketch dang mo (de UI chuyen sang tab Code + nhay toi loi dau). */
    fun onDiagDone(m: JSONObject): Boolean {
        if (m.optString("sketch") != name) return false
        val errors = m.optInt("errors")
        val task = if (m.optString("task") == "compile") "Kiểm tra" else "Nạp"
        message = when {
            errors > 0 -> "$task: $errors lỗi — chạm vào lỗi để nhảy tới"
            m.optBoolean("ok") -> if (task == "Kiểm tra") "Kiểm tra: không có lỗi ✓" else "Compile ổn, đã nạp ✓"
            else -> "$task lỗi (không phải lỗi code, xem log)"
        }
        // Tu nhay toi loi dau: chi cuon toi, khong bat ban phim (man nho, ban phim che mat nua man hinh).
        if (errors > 0) diags.firstOrNull { it.error }?.let { jump(it, focus = false) }
        return errors > 0
    }

    /** Lan nhay gan nhat co can focus o soan (mo ban phim) khong. */
    var jumpFocus = true
        private set

    fun jump(d: Diag, focus: Boolean = true) {
        jumpFocus = focus
        val i = files.indexOfFirst { it.path == d.file }
        if (i < 0) return
        if (i != index) select(i)
        val text = value.text
        var off = 0
        repeat(d.line - 1) { off = text.indexOf('\n', off).let { p -> if (p < 0) text.length else p + 1 } }
        off = (off + d.col - 1).coerceAtMost(text.indexOf('\n', off).let { if (it < 0) text.length else it })
        value = value.copy(selection = TextRange(off.coerceIn(0, text.length)))
        suggestions = emptyList()
        scrollLine = d.line
        scrollTick++
    }

    // ---------- Sketch / file ----------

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
        board = null
        showDiagsOf(n)
        select(0)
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
        select(files.lastIndex)
        dirty = true
        return null
    }

    fun removeCurrent(): String? {
        val f = current ?: return null
        if (f.path == mainPath) return "Không xoá được file chính $mainPath"
        files.removeAt(index)
        diags.removeAll { it.file == f.path }
        select(0)
        dirty = true
        return null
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
            diags.clear()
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
        select(0)
        dirty = true
        message = "Đã nhập ${read.size - skipped.size} file" + if (skipped.isNotEmpty()) " (bỏ qua: ${skipped.joinToString()})" else ""
    }

    /** upload = Luu + Nap; compile = Luu + Kiem tra (chi compile, khong can ESP). */
    fun save(upload: Boolean, compile: Boolean = false) {
        if (name.isEmpty()) { message = "Chưa có sketch để lưu"; return }
        val arr = JSONArray()
        files.forEach { arr.put(JSONObject().put("path", it.path).put("content", it.content)) }
        busy = true
        pendingUpload = upload
        message = when { upload -> "Đang lưu rồi nạp…"; compile -> "Đang lưu rồi kiểm tra… (có thể mất 1–3 phút)"; else -> "Đang lưu…" }
        send(JSONObject().put("t", "sketch.save").put("name", name).put("files", arr).put("upload", upload).put("compile", compile && !upload))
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
                board = if (m.isNull("board")) null else m.optString("board")
                showDiagsOf(name)
                select(0)
                dirty = false
                message = "Đã mở $name (${files.size} file)"
            }
            "sketch.saved" -> {
                if (!ok) { message = "Lỗi: " + m.optString("error"); return false }
                dirty = false
                if (!message.startsWith("Đang lưu rồi")) message = "Đã lưu $name lên PC"
                return pendingUpload.also { pendingUpload = false }
            }
            else -> message = "Lỗi: " + m.optString("error") // "sketch.xxx.error" tu PC
        }
        return false
    }

    private var pendingUpload = false
}
