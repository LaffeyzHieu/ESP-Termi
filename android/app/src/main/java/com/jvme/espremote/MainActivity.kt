package com.jvme.espremote

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.viewModels
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

class MainActivity : ComponentActivity() {
    private val vm: EspViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Cho test qua adb: am start ... --es url http://x:8765 -> tu dien va ket noi.
        intent.getStringExtra("sketch")?.let { vm.sketch = it }
        intent.getStringExtra("pin")?.let { vm.pin = it }
        intent.getStringExtra("url")?.let { if (!vm.wantConnected) { vm.url = it; vm.connect() } }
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
    var cmd by remember { mutableStateOf("") }
    val listState = rememberLazyListState()

    LaunchedEffect(vm.log.size) {
        if (vm.log.isNotEmpty()) listState.scrollToItem(vm.log.size - 1)
    }

    Column(
        Modifier.fillMaxSize().safeDrawingPadding().imePadding().padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(
                vm.url, { vm.url = it }, Modifier.weight(1f),
                label = { Text("Địa chỉ PC") }, singleLine = true, enabled = !vm.wantConnected,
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
            ) { Text(if (vm.wantConnected) "Ngắt" else "Kết nối") }
        }

        Text(
            "${vm.connState}   |   ${vm.comStatus}",
            fontSize = 13.sp,
            color = if (vm.connected && vm.comOpen) Color(0xFF1D9E75) else MaterialTheme.colorScheme.error,
        )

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
