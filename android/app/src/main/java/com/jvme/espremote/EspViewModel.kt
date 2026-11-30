package com.jvme.espremote

import android.app.Application
import android.os.Handler
import android.os.Looper
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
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
    var showCode by mutableStateOf(false)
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
                }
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
                        "diag.clear" -> editor.onDiagClear(m.optString("sketch"))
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
