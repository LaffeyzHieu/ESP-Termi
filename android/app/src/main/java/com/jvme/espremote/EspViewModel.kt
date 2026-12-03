package com.jvme.espremote

import android.app.Application
import android.os.Handler
import android.os.Looper
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.edit
import androidx.lifecycle.AndroidViewModel
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject
import java.util.concurrent.TimeUnit

/** line = serial tu ESP, sys = thong bao cua PC/app, tx = lenh vua gui xuong ESP, build = log arduino-cli */
data class LogLine(val kind: String, val text: String)
data class PortInfo(val port: String, val name: String)
data class BoardPreset(val id: String, val label: String, val fqbn: String)
data class LibItem(val name: String, val version: String, val author: String, val sentence: String, val installed: String?)
data class MissingLib(val header: String, val candidates: List<String>)

/**
 * Ket noi WebSocket toi app khay tren PC. Giao thuc JSON giong het trang web test:
 *   PC -> app: {t:"line"|"sys"|"tx"|"build", s, ts} | {t:"status", port, open, baud, clients, uploading, sketches}
 *              {t:"sketch", name, files} | {t:"sketch.saved", name, ok, error}
 *   app -> PC: {t:"send", s} | {t:"upload", sketch} | {t:"sketch.get", name} | {t:"sketch.save", name, files, upload}
 */
class EspViewModel(app: Application) : AndroidViewModel(app) {
    private val prefs = app.getSharedPreferences("esp", 0)

    var url by mutableStateOf(prefs.getString("url", "")!!)
    var sketch by mutableStateOf(prefs.getString("sketch", "Led456")!!)
    var pin by mutableStateOf(prefs.getString("pin", "")!!)
    var connState by mutableStateOf("Chưa kết nối")
        private set
    var connected by mutableStateOf(false)
        private set
    var wantConnected by mutableStateOf(false)
        private set
    var comStatus by mutableStateOf("COM ?")
        private set
    var comOpen by mutableStateOf(false)
        private set
    var uploading by mutableStateOf(false)
        private set
    var compiling by mutableStateOf(false)
        private set
    val log = mutableStateListOf<LogLine>()
    /** Ten cac sketch dang co trong thu muc sketches\ tren PC. */
    var sketches by mutableStateOf(listOf<String>())
        private set
    /** Tab dang mo: 0 = Dieu khien, 1 = Code, 2 = Thu vien. */
    var tab by mutableIntStateOf(0)
    var showCode: Boolean
        get() = tab == 1
        set(v) { tab = if (v) 1 else 0 }

    // --- Cong COM / baud (PC gui danh sach trong status) ---
    var ports by mutableStateOf(listOf<PortInfo>())
        private set
    var currentPort by mutableStateOf<String?>(null)
        private set
    /** null = PC tu chon cong. */
    var preferredPort by mutableStateOf<String?>(null)
        private set
    var baud by mutableIntStateOf(115200)
        private set
    var bauds by mutableStateOf(listOf(115200))
        private set

    // --- Board ---
    var boards by mutableStateOf(listOf<BoardPreset>())
        private set
    var defaultFqbn by mutableStateOf("")
        private set

    // --- Thu vien ---
    var libQuery by mutableStateOf("")
    val libResults = mutableStateListOf<LibItem>()
    val installedLibs = mutableStateListOf<Pair<String, String>>()
    var libSearching by mutableStateOf(false)
        private set
    var libMessage by mutableStateOf("Tìm theo tên thư viện hoặc tên file .h (vd: NeoPixel, TinyGPSPlus.h)")
        private set
    var installingLib by mutableStateOf(false)
        private set
    /** Thieu file .h sau compile: sketch -> danh sach goi y. */
    private val missingBySketch = mutableStateMapOf<String, List<MissingLib>>()
    fun missingFor(sketch: String) = missingBySketch[sketch].orEmpty()

    /** Sketch can mo ngay khi ket noi xong (hook test qua adb: --es open Ten). */
    var openWhenConnected: String? = null
    val editor = SketchEditor(::sendJson)

    private val client = OkHttpClient.Builder().pingInterval(15, TimeUnit.SECONDS).build()
    private val main = Handler(Looper.getMainLooper())
    private var ws: WebSocket? = null
    private var lastTs = 0L

    fun connect() {
        prefs.edit { putString("url", url.trim()); putString("sketch", sketch.trim()); putString("pin", pin.trim()) }
        wantConnected = true
        open()
    }

    fun disconnect() {
        wantConnected = false
        ws?.close(1000, null)
        ws = null
        connected = false
        connState = "Chưa kết nối"
    }

    fun send(text: String) = sendJson(JSONObject().put("t", "send").put("s", text))

    fun upload() {
        prefs.edit { putString("sketch", sketch.trim()) }
        sendJson(JSONObject().put("t", "upload").put("sketch", sketch.trim()))
    }

    fun clear() = log.clear()

    /** port = null -> PC tu chon cong dau tien tim thay. */
    fun setSerial(port: String?, newBaud: Int) =
        sendJson(JSONObject().put("t", "serial.config").put("port", port ?: JSONObject.NULL).put("baud", newBaud))

    /** fqbn = null -> bo cau hinh rieng, dung board mac dinh cua PC. */
    fun setBoard(fqbn: String?) {
        if (editor.name.isEmpty()) return
        sendJson(JSONObject().put("t", "sketch.board").put("name", editor.name).put("fqbn", fqbn ?: JSONObject.NULL))
    }

    fun searchLibs() {
        val q = libQuery.trim()
        if (q.length < 2) { libMessage = "Gõ ít nhất 2 ký tự"; return }
        libSearching = true
        libMessage = "Đang tìm \"$q\"… (PC cần ~5–10 giây)"
        sendJson(JSONObject().put("t", "lib.search").put("q", q))
    }

    fun refreshInstalledLibs() = sendJson(JSONObject().put("t", "lib.list"))

    fun installLib(name: String) {
        libMessage = "Đang cài $name…"
        sendJson(JSONObject().put("t", "lib.install").put("name", name))
    }

    fun sendJson(o: JSONObject) {
        if (ws?.send(o.toString()) != true) add("sys", "Chưa kết nối PC, chưa gửi được")
    }

    private fun open() {
        ws?.cancel()
        connState = "Đang kết nối…"
        val base = url.trim().trimEnd('/').let { if (it.startsWith("http")) it else "http://$it" }
        val wsUrl = "$base/ws".toHttpUrlOrNull()?.newBuilder()?.addQueryParameter("pin", pin.trim())?.build()
        val request = try { Request.Builder().url(wsUrl ?: throw IllegalArgumentException()).build() } catch (e: IllegalArgumentException) {
            connState = "Địa chỉ sai"; wantConnected = false; return
        }
        ws = client.newWebSocket(request, Listener())
    }

    private fun add(kind: String, text: String) {
        log.add(LogLine(kind, text))
        if (log.size > 2000) log.removeRange(0, log.size - 2000)
    }

    /** Callback OkHttp chay o thread nen -> day ve main thread; bo qua callback cua socket cu. */
    private inner class Listener : WebSocketListener() {
        private fun ui(ws: WebSocket, block: () -> Unit) {
            main.post { if (ws === this@EspViewModel.ws) block() }
        }

        override fun onOpen(webSocket: WebSocket, response: Response) = ui(webSocket) {
            connected = true; connState = "Đã kết nối PC"
            openWhenConnected?.let { editor.open(it); openWhenConnected = null }
        }

        override fun onMessage(webSocket: WebSocket, text: String) = ui(webSocket) {
            val m = try { JSONObject(text) } catch (_: Exception) { return@ui }
            when (val t = m.optString("t")) {
                "status" -> {
                    uploading = m.optBoolean("uploading")
                    compiling = m.optString("task") == "compile"
                    comOpen = m.optBoolean("open") && !uploading
                    val port = if (m.isNull("port")) "COM ?" else m.optString("port")
                    val state = if (uploading) "đang nạp" else if (compiling) "đang kiểm tra" else if (comOpen) "mở" else "đóng"
                    comStatus = "$port · $state · ${m.optInt("baud")}"
                    m.optJSONArray("sketches")?.let { a -> sketches = List(a.length()) { a.getString(it) } }
                    installingLib = m.optString("task") == "lib"
                    currentPort = if (m.isNull("port")) null else m.optString("port")
                    preferredPort = if (m.isNull("preferred")) null else m.optString("preferred")
                    baud = m.optInt("baud", baud)
                    m.optJSONArray("bauds")?.let { a -> bauds = List(a.length()) { a.getInt(it) } }
                    m.optJSONArray("ports")?.let { a ->
                        ports = List(a.length()) { a.getJSONObject(it).let { p -> PortInfo(p.optString("port"), p.optString("name")) } }
                    }
                    m.optJSONArray("boards")?.let { a ->
                        boards = List(a.length()) { a.getJSONObject(it).let { b -> BoardPreset(b.optString("id"), b.optString("label"), b.optString("fqbn")) } }
                    }
                    defaultFqbn = m.optString("defaultFqbn", defaultFqbn)
                }
                "sketch.board" -> {
                    if (m.optBoolean("ok")) editor.board = if (m.isNull("board")) null else m.optString("board")
                    else add("sys", "Đổi board lỗi: " + m.optString("error"))
                }
                "serial.config" -> if (!m.optBoolean("ok")) add("sys", "Đổi cổng/baud lỗi: " + m.optString("error"))
                "lib.results" -> {
                    libSearching = false
                    libResults.clear()
                    if (!m.optBoolean("ok")) { libMessage = m.optString("error"); return@ui }
                    val a = m.optJSONArray("items")
                    for (i in 0 until (a?.length() ?: 0)) a!!.getJSONObject(i).let { o ->
                        libResults.add(LibItem(o.optString("name"), o.optString("version"), o.optString("author"),
                            o.optString("sentence"), if (o.isNull("installed")) null else o.optString("installed")))
                    }
                    libMessage = "${libResults.size} kết quả cho \"${m.optString("q")}\""
                }
                "lib.list" -> {
                    installedLibs.clear()
                    val a = m.optJSONArray("items")
                    for (i in 0 until (a?.length() ?: 0)) a!!.getJSONObject(i).let { installedLibs.add(it.optString("name") to it.optString("version")) }
                }
                "lib.search.error", "lib.list.error" -> { libSearching = false; libMessage = "Lỗi: " + m.optString("error") }
                "sketch", "sketch.saved", "sketch.get.error", "sketch.save.error" -> {
                    // Luu + nap xong buoc luu -> chuyen sang tab log de xem compile / nap.
                    if (editor.onReply(m)) showCode = false
                }
                else -> {
                    // Vao lai thi PC gui lai lich su: bo dong da hien roi.
                    val ts = m.optLong("ts")
                    if (ts != 0L && ts <= lastTs) return@ui
                    if (ts != 0L) lastTs = ts
                    when (t) {
                        "diag.clear" -> { editor.onDiagClear(m.optString("sketch")); missingBySketch.remove(m.optString("sketch")) }
                        "lib.missing" -> {
                            val sk = m.optString("sketch")
                            val c = m.optJSONArray("candidates")
                            val item = MissingLib(m.optString("header"), List(c?.length() ?: 0) { c!!.getString(it) })
                            missingBySketch[sk] = missingFor(sk).filter { it.header != item.header } + item
                            add("sys", "Thiếu ${item.header}" + if (item.candidates.isNotEmpty()) " → cài: ${item.candidates.joinToString()}" else "")
                        }
                        "lib.installed" -> {
                            val name = m.optString("name")
                            if (m.optBoolean("ok")) {
                                // Bo cac dong "thieu .h" ma thu vien vua cai giai quyet duoc.
                                missingBySketch.keys.toList().forEach { k -> missingBySketch[k] = missingFor(k).filter { name !in it.candidates } }
                                libResults.replaceAll { if (it.name == name) it.copy(installed = it.version) else it }
                                libMessage = "Đã cài $name ✓ — bấm Kiểm tra lại code"
                                refreshInstalledLibs()
                            } else libMessage = "Cài $name lỗi — xem log tab Điều khiển"
                        }
                        "diag" -> { editor.onDiag(m); add("diag", m.optString("s")) }
                        // Co loi trong sketch dang mo -> quay ve tab Code, nhay toi loi dau.
                        "diag.done" -> if (editor.onDiagDone(m)) showCode = true
                        else -> add(t, m.optString("s"))
                    }
                }
            }
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) = lost(webSocket, "PC đóng kết nối")
        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            // Sai PIN: dung han, khong thu lai (thu lai chi lam PC khoa IP lau hon).
            when (response?.code) {
                401 -> stop(webSocket, "Sai mã PIN (xem ở icon khay trên PC)")
                429 -> stop(webSocket, "Sai PIN nhiều lần, chờ 60 giây")
                else -> lost(webSocket, t.message ?: "lỗi mạng")
            }
        }

        private fun stop(webSocket: WebSocket, why: String) = ui(webSocket) {
            wantConnected = false
            connected = false
            comOpen = false
            connState = why
        }

        private fun lost(webSocket: WebSocket, why: String) = ui(webSocket) {
            connected = false
            comOpen = false
            if (wantConnected) {
                connState = "Mất kết nối ($why), thử lại…"
                main.postDelayed({ if (wantConnected && ws === webSocket) open() }, 2000)
            }
        }
    }

    override fun onCleared() {
        wantConnected = false
        ws?.cancel()
        client.dispatcher.executorService.shutdown()
    }
}
