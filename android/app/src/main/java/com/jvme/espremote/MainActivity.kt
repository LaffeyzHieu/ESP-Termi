package com.jvme.espremote

import android.app.Activity
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilterChip
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

class MainActivity : ComponentActivity() {
    private val vm: EspViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Cho test qua adb: am start ... --es url http://x:8765 --es pin 123456 --es open Sketch
        intent.getStringExtra("sketch")?.let { vm.sketch = it }
        intent.getStringExtra("pin")?.let { vm.pin = it }
        intent.getStringExtra("url")?.let { if (!vm.wantConnected) { vm.url = it; vm.connect() } }
        intent.getStringExtra("open")?.let { name -> vm.showCode = true; window.decorView.postDelayed({ vm.editor.open(name) }, 2500) }
        setContent {
            MaterialTheme(colorScheme = if (isSystemInDarkTheme()) darkColorScheme() else lightColorScheme()) {
                Surface(Modifier.fillMaxSize()) { Screen(vm) }
            }
        }
    }
}

// Ban test: UI don gian, chi lo tinh nang. Lam dep sau.
@Composable
fun Screen(vm: EspViewModel) {
    Column(
        Modifier.fillMaxSize().safeDrawingPadding().imePadding().padding(horizontal = 12.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(
                vm.url, { vm.url = it }, Modifier.weight(1f),
                label = { Text("Địa chỉ PC") }, placeholder = { Text("http://192.168.1.x:8765") },
                singleLine = true, enabled = !vm.wantConnected,
            )
            OutlinedTextField(
                vm.pin, { vm.pin = it.filter(Char::isDigit).take(6) }, Modifier.width(96.dp),
                label = { Text("PIN") }, singleLine = true, enabled = !vm.wantConnected,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                visualTransformation = PasswordVisualTransformation(),
            )
            Button(
                onClick = { if (vm.wantConnected) vm.disconnect() else vm.connect() },
                modifier = Modifier.padding(top = 8.dp),
            ) { Text(if (vm.wantConnected) "Ngắt" else "Nối") }
        }

        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            FilterChip(!vm.showCode, { vm.showCode = false }, { Text("Điều khiển") })
            FilterChip(vm.showCode, { vm.showCode = true }, { Text("Code") })
            Text(
                "${vm.connState} | ${vm.comStatus}", Modifier.weight(1f),
                fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis,
                color = if (vm.connected && vm.comOpen) Color(0xFF1D9E75) else MaterialTheme.colorScheme.error,
            )
        }

        if (vm.showCode) CodePane(vm) else ControlPane(vm)
    }
}

@Composable
fun ControlPane(vm: EspViewModel) {
    var cmd by remember { mutableStateOf("") }
    val listState = rememberLazyListState()
    LaunchedEffect(vm.log.size) { if (vm.log.isNotEmpty()) listState.scrollToItem(vm.log.size - 1) }

    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), state = listState) {
            itemsIndexed(vm.log) { _, line ->
                Text(
                    when (line.kind) { "tx" -> "> ${line.text}"; "sys" -> "[PC] ${line.text}"; else -> line.text },
                    fontFamily = FontFamily.Monospace,
                    fontSize = 12.sp,
                    color = when (line.kind) {
                        "sys" -> Color(0xFF378ADD)
                        "tx" -> Color(0xFFBA7517)
                        "build" -> Color(0xFF888780)
                        else -> MaterialTheme.colorScheme.onSurface
                    },
                )
            }
        }

        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            listOf("led on", "led off", "blink").forEach { c ->
                OutlinedButton(onClick = { vm.send(c) }) { Text(c, fontSize = 12.sp) }
            }
            OutlinedButton(onClick = vm::clear) { Text("Xoá", fontSize = 12.sp) }
        }

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(cmd, { cmd = it }, Modifier.weight(1f), label = { Text("Gửi xuống ESP") }, singleLine = true)
            Button(
                onClick = { if (cmd.isNotBlank()) { vm.send(cmd.trim()); cmd = "" } },
                modifier = Modifier.padding(top = 8.dp),
            ) { Text("Gửi") }
        }

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(vm.sketch, { vm.sketch = it }, Modifier.weight(1f), label = { Text("Sketch trên PC") }, singleLine = true)
            Button(onClick = vm::upload, enabled = !vm.uploading, modifier = Modifier.padding(top = 8.dp)) {
                Text(if (vm.uploading) "Đang nạp…" else "Nạp")
            }
        }
    }
}

/** Hop thoai nhap 1 dong chu (ten sketch moi / ten file moi). onOk tra ve loi hoac null. */
private data class Ask(val title: String, val hint: String, val onOk: (String) -> String?)

@Composable
fun CodePane(vm: EspViewModel) {
    val ed = vm.editor
    val ctx = LocalContext.current
    var menu by remember { mutableStateOf(false) }
    var ask by remember { mutableStateOf<Ask?>(null) }
    var confirm by remember { mutableStateOf<Pair<String, () -> Unit>?>(null) }
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isNotEmpty()) ed.import(ctx.contentResolver, uris)
    }
    // Mo sketch khac khi dang co thay doi chua luu -> hoi truoc.
    fun guarded(action: () -> Unit) { if (ed.dirty) confirm = "Bỏ thay đổi chưa lưu của ${ed.name}?" to action else action() }
    // Bam Back khi con thay doi chua luu: hoi truoc khi thoat app (thoat la mat het).
    BackHandler(enabled = ed.dirty) {
        confirm = "Thoát mà chưa lưu ${ed.name}?" to { (ctx as? Activity)?.finish() }
    }

    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            Box {
                OutlinedButton(onClick = { menu = true }) {
                    Text((if (ed.name.isEmpty()) "Chọn sketch" else ed.name) + (if (ed.dirty) " •" else "") + " ▾", maxLines = 1)
                }
                DropdownMenu(menu, { menu = false }) {
                    vm.sketches.forEach { s ->
                        DropdownMenuItem({ Text(s) }, { menu = false; guarded { ed.open(s) } })
                    }
                    DropdownMenuItem({ Text("＋ Sketch mới…") }, {
                        menu = false
                        guarded { ask = Ask("Sketch mới", "Tên (vd MyLamp)") { ed.newSketch(it) } }
                    })
                }
            }
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { picker.launch(arrayOf("*/*")) }) { Text("Nhập file") }
        }

        // Cac file trong sketch: cuon ngang khi nhieu file.
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            ed.files.forEachIndexed { i, f ->
                FilterChip(i == ed.index, { ed.index = i }, { Text(f.path, fontSize = 12.sp) })
            }
            if (ed.name.isNotEmpty())
                FilterChip(false, { ask = Ask("Thêm file", "vd config.h, wifi.cpp, src/util.h") { ed.addFile(it.trim()) } }, { Text("＋") })
        }

        Editor(ed, Modifier.weight(1f).fillMaxWidth())

        Text(ed.message, fontSize = 12.sp, maxLines = 2, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(
                onClick = { ed.current?.let { f -> confirm = "Xoá file ${f.path}?" to { ed.removeCurrent()?.let { /* file chinh: bo qua */ } } } },
                enabled = ed.current != null && ed.current?.path != ed.mainPath,
            ) { Text("Xoá file") }
            Spacer(Modifier.weight(1f))
            OutlinedButton(onClick = { ed.save(false) }, enabled = ed.name.isNotEmpty() && !ed.busy) { Text("Lưu") }
            Button(onClick = { ed.save(true) }, enabled = ed.name.isNotEmpty() && !ed.busy && !vm.uploading) { Text("Lưu + Nạp") }
        }
    }

    ask?.let { a ->
        var text by remember(a) { mutableStateOf("") }
        var err by remember(a) { mutableStateOf<String?>(null) }
        AlertDialog(
            onDismissRequest = { ask = null },
            title = { Text(a.title) },
            text = {
                Column {
                    OutlinedTextField(
                        text, { text = it; err = null }, singleLine = true, placeholder = { Text(a.hint) },
                        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.None, keyboardType = KeyboardType.Ascii),
                    )
                    err?.let { Text(it, color = MaterialTheme.colorScheme.error, fontSize = 12.sp) }
                }
            },
            confirmButton = { TextButton({ err = a.onOk(text.trim()); if (err == null) ask = null }) { Text("OK") } },
            dismissButton = { TextButton({ ask = null }) { Text("Huỷ") } },
        )
    }
    confirm?.let { (msg, action) ->
        AlertDialog(
            onDismissRequest = { confirm = null },
            text = { Text(msg) },
            confirmButton = { TextButton({ confirm = null; action() }) { Text("Đồng ý") } },
            dismissButton = { TextButton({ confirm = null }) { Text("Huỷ") } },
        )
    }
}

/** O soan code: chu mono, khong tu xuong dong (cuon ngang) cho de doc code tren man nho. */
@Composable
fun Editor(ed: SketchEditor, modifier: Modifier) {
    val f = ed.current
    val color = MaterialTheme.colorScheme.onSurface
    BoxWithConstraints(
        modifier.border(BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), RoundedCornerShape(8.dp))
    ) {
        val minW = maxWidth
        val minH = maxHeight
        Box(Modifier.verticalScroll(rememberScrollState()).horizontalScroll(rememberScrollState())) {
            if (f == null) {
                Text("Chưa mở file nào", Modifier.padding(12.dp), color = MaterialTheme.colorScheme.onSurfaceVariant)
            } else {
                BasicTextField(
                    value = f.content,
                    onValueChange = ed::edit,
                    textStyle = TextStyle(fontFamily = FontFamily.Monospace, fontSize = 13.sp, color = color),
                    cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                    keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, keyboardType = KeyboardType.Ascii),
                    modifier = Modifier.widthIn(min = minW).heightIn(min = minH).padding(10.dp),
                )
            }
        }
    }
}
