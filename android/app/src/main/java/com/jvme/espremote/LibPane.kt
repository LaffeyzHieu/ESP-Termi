package com.jvme.espremote

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** Tab Thu vien: tim + cai thu vien Arduino tren PC (arduino-cli lib search / lib install). */
@Composable
fun LibPane(vm: EspViewModel) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(
                vm.libQuery, { vm.libQuery = it }, Modifier.weight(1f),
                label = { Text("Tìm thư viện") }, placeholder = { Text("NeoPixel, DHT, TinyGPSPlus.h…") }, singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = { vm.searchLibs() }),
            )
            Button(onClick = vm::searchLibs, enabled = !vm.libSearching, modifier = Modifier.padding(top = 8.dp)) {
                Text(if (vm.libSearching) "…" else "Tìm")
            }
        }
        Text(vm.libMessage, fontSize = 12.sp, color = MaterialTheme.colorScheme.onSurfaceVariant)

        LazyColumn(Modifier.weight(1f).fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            items(vm.libResults, key = { it.name }) { lib ->
                Column(Modifier.fillMaxWidth().padding(vertical = 6.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text(lib.name, fontWeight = FontWeight.Medium, fontSize = 14.sp)
                            Text(
                                "v${lib.version}" + (if (lib.author.isNotBlank()) " · ${lib.author}" else "") +
                                    (lib.installed?.let { " · đã cài v$it" } ?: ""),
                                fontSize = 11.sp, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
                        }
                        val upToDate = lib.installed == lib.version
                        OutlinedButton(onClick = { vm.installLib(lib.name) }, enabled = !upToDate && !vm.installingLib) {
                            Text(when { upToDate -> "Đã cài"; lib.installed != null -> "Cập nhật"; else -> "Cài" }, fontSize = 12.sp)
                        }
                    }
                    if (lib.sentence.isNotBlank())
                        Text(lib.sentence, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
                HorizontalDivider()
            }
            // Chua tim gi: hien danh sach da cai.
            if (vm.libResults.isEmpty() && vm.installedLibs.isNotEmpty()) {
                item { Text("Đã cài trên PC (${vm.installedLibs.size})", fontWeight = FontWeight.Medium, modifier = Modifier.padding(top = 8.dp)) }
                items(vm.installedLibs, key = { "i:" + it.first }) { (n, v) ->
                    Text("$n  v$v", fontSize = 13.sp, modifier = Modifier.padding(vertical = 3.dp))
                }
            }
        }
    }
}

/** Duoi o soan code: "Thieu X.h -> [Cai ThuVien]" sau lan compile gan nhat. */
@Composable
fun MissingLibs(vm: EspViewModel) {
    val missing = vm.missingFor(vm.editor.name)
    if (missing.isEmpty()) return
    Column(
        Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.tertiaryContainer.copy(alpha = 0.5f), RoundedCornerShape(6.dp))
            .padding(horizontal = 8.dp, vertical = 4.dp)
    ) {
        missing.forEach { m ->
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                Text("Thiếu ${m.header}", fontSize = 12.sp, modifier = Modifier.weight(1f))
                if (m.candidates.isEmpty())
                    TextButton(onClick = { vm.libQuery = m.header.substringBeforeLast('.'); vm.tab = 2; vm.searchLibs() }) { Text("Tìm…", fontSize = 12.sp) }
                m.candidates.take(2).forEach { c ->
                    TextButton(onClick = { vm.installLib(c) }, enabled = !vm.installingLib) { Text("Cài $c", fontSize = 12.sp, maxLines = 1) }
                }
            }
        }
    }
}
