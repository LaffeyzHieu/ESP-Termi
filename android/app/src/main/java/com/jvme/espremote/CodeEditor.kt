package com.jvme.espremote

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

private val CODE_STYLE = TextStyle(fontFamily = FontFamily.Monospace, fontSize = 13.sp, lineHeight = 19.sp)

/** Mau cu phap C/C++ (sang/toi). */
private data class SyntaxColors(val comment: Color, val string: Color, val pre: Color, val keyword: Color, val number: Color)

private val LIGHT = SyntaxColors(Color(0xFF6A8F3A), Color(0xFFB5651D), Color(0xFF8B3DAF), Color(0xFF1F5FBF), Color(0xFF0F7F6E))
private val DARK = SyntaxColors(Color(0xFF8DB86A), Color(0xFFE8A66A), Color(0xFFC79BEA), Color(0xFF7FB2F0), Color(0xFF5DCAA5))

private val KEYWORDS = setOf(
    "if", "else", "for", "while", "do", "switch", "case", "default", "break", "continue", "return", "goto",
    "void", "int", "long", "short", "char", "float", "double", "bool", "unsigned", "signed", "const", "static",
    "volatile", "struct", "class", "enum", "union", "typedef", "public", "private", "protected", "new", "delete",
    "true", "false", "nullptr", "NULL", "sizeof", "auto", "inline", "extern", "namespace", "using", "template",
    "uint8_t", "uint16_t", "uint32_t", "uint64_t", "int8_t", "int16_t", "int32_t", "int64_t", "size_t",
    "String", "byte", "boolean", "HIGH", "LOW", "INPUT", "OUTPUT", "INPUT_PULLUP",
)

// 1 lan quet: comment khoi | comment dong | chuoi | ky tu | chi thi #... | so | tu
private val TOKEN_RX = Regex("""(/\*[\s\S]*?(?:\*/|$))|(//[^\n]*)|("(?:\\.|[^"\\\n])*"?)|('(?:\\.|[^'\\\n])*'?)|(^[ \t]*#\s*[a-z]+)|(\b(?:0x[0-9A-Fa-f]+|\d+(?:\.\d+)?)[uUlLfF]*\b)|([A-Za-z_]\w*)""", RegexOption.MULTILINE)

private class Highlighter(private val c: SyntaxColors) : VisualTransformation {
    override fun filter(text: AnnotatedString): TransformedText {
        val s = text.text
        val out = buildAnnotatedString {
            append(s)
            for (m in TOKEN_RX.findAll(s)) {
                val g = m.groups
                val style = when {
                    g[1] != null || g[2] != null -> SpanStyle(color = c.comment, fontStyle = FontStyle.Italic)
                    g[3] != null || g[4] != null -> SpanStyle(color = c.string)
                    g[5] != null -> SpanStyle(color = c.pre)
                    g[6] != null -> SpanStyle(color = c.number)
                    g[7] != null && m.value in KEYWORDS -> SpanStyle(color = c.keyword)
                    else -> null
                } ?: continue
                addStyle(style, m.range.first, m.range.last + 1)
            }
        }
        return TransformedText(out, OffsetMapping.Identity)
    }
}

/**
 * O soan code: so dong ben trai, to mau cu phap, to do dong loi, khong tu xuong dong (cuon ngang).
 * Cuon toi dong loi moi khi ed.scrollTick tang.
 */
@Composable
fun CodeEditor(ed: SketchEditor, modifier: Modifier, onFocus: (Boolean) -> Unit) {
    val f = ed.current
    val dark = isSystemInDarkTheme()
    val highlighter = remember(dark) { Highlighter(if (dark) DARK else LIGHT) }
    val onSurface = MaterialTheme.colorScheme.onSurface
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    val errBg = MaterialTheme.colorScheme.error.copy(alpha = 0.18f)
    val warnBg = Color(0xFFEF9F27).copy(alpha = 0.18f)
    val vScroll = rememberScrollState()
    val hScroll = rememberScrollState()
    var layout by remember { mutableStateOf<TextLayoutResult?>(null) }
    val focus = remember { FocusRequester() }
    val density = LocalDensity.current

    val fileDiags = if (f != null) ed.diagsFor(f.path) else emptyList()
    val errLines = fileDiags.filter { it.error }.map { it.line }.toSet()
    val warnLines = fileDiags.filter { !it.error }.map { it.line }.toSet()

    // Nhay toi loi: cuon doc toi dong, cuon ngang toi cot, roi focus de thay con tro.
    LaunchedEffect(ed.scrollTick) {
        if (ed.scrollTick == 0) return@LaunchedEffect
        val l = layout ?: return@LaunchedEffect
        val line = (ed.scrollLine - 1).coerceIn(0, (l.lineCount - 1).coerceAtLeast(0))
        val padPx = with(density) { 60.dp.toPx() }
        vScroll.animateScrollTo((l.getLineTop(line) - padPx).toInt().coerceAtLeast(0))
        val x = l.getHorizontalPosition(ed.value.selection.start.coerceAtMost(ed.value.text.length), true)
        hScroll.animateScrollTo((x - padPx).toInt().coerceAtLeast(0))
        if (ed.jumpFocus) runCatching { focus.requestFocus() }
    }

    BoxWithConstraints(modifier.border(BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), RoundedCornerShape(8.dp))) {
        val minW = maxWidth
        val minH = maxHeight
        val viewW = with(density) { maxWidth.toPx() }
        val viewH = with(density) { maxHeight.toPx() }

        // Giu con tro luon trong tam nhin khi go (o soan nam trong 2 thanh cuon tu lam nen phai tu tinh).
        LaunchedEffect(ed.value.text, ed.value.selection) {
            val l = layout ?: return@LaunchedEffect
            val off = ed.value.selection.end.coerceIn(0, l.layoutInput.text.length)
            val r = l.getCursorRect(off)
            val pad = with(density) { 8.dp.toPx() }
            val gutterW = with(density) { 40.dp.toPx() }
            val top = r.top + pad; val bottom = r.bottom + pad * 2
            if (top < vScroll.value) vScroll.scrollTo(top.toInt())
            else if (bottom > vScroll.value + viewH) vScroll.scrollTo((bottom - viewH).toInt())
            val x = r.left + pad
            if (x < hScroll.value) hScroll.scrollTo((x - pad * 4).toInt().coerceAtLeast(0))
            else if (x > hScroll.value + viewW - gutterW - pad * 2) hScroll.scrollTo((x - (viewW - gutterW) + pad * 4).toInt())
        }
        if (f == null) {
            Text("Chưa mở file nào", Modifier.padding(12.dp), color = muted)
            return@BoxWithConstraints
        }
        Row(Modifier.verticalScroll(vScroll)) {
            // So dong: cung font + lineHeight voi o soan nen thang hang (code khong tu xuong dong).
            val lines = ed.value.text.count { it == '\n' } + 1
            val gutter = buildAnnotatedString {
                for (i in 1..lines) {
                    val col = when (i) { in errLines -> MaterialTheme.colorScheme.error; in warnLines -> Color(0xFFBA7517); else -> muted }
                    withStyle(SpanStyle(color = col)) { append(i.toString()) }
                    if (i < lines) append('\n')
                }
            }
            Text(
                gutter, style = CODE_STYLE, textAlign = TextAlign.End,
                modifier = Modifier.background(MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.4f))
                    .padding(start = 6.dp, end = 6.dp, top = 8.dp, bottom = 8.dp).widthIn(min = 28.dp),
            )
            Box(Modifier.horizontalScroll(hScroll)) {
                BasicTextField(
                    value = ed.value,
                    onValueChange = ed::onValueChange,
                    textStyle = CODE_STYLE.copy(color = onSurface),
                    cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                    visualTransformation = highlighter,
                    // Kieu "password": bo go tieng Viet (Telex/VNI) va goi y/tu sua cua ban phim tu tat,
                    // neu khong go "if" se thanh "ì". Chu van hien binh thuong vi khong co PasswordVisualTransformation.
                    keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, keyboardType = KeyboardType.Password),
                    onTextLayout = { layout = it },
                    modifier = Modifier
                        .focusRequester(focus)
                        .onFocusChanged { onFocus(it.isFocused) }
                        .widthIn(min = minW).heightIn(min = minH)
                        .drawBehind {
                            // To nen dong co loi / canh bao.
                            val l = layout ?: return@drawBehind
                            for ((lines2, col) in listOf(warnLines to warnBg, errLines to errBg)) for (ln in lines2) {
                                if (ln - 1 !in 0 until l.lineCount) continue
                                val top = l.getLineTop(ln - 1) + 8.dp.toPx()
                                drawRect(col, Offset(0f, top), Size(size.width, l.getLineBottom(ln - 1) - l.getLineTop(ln - 1)))
                            }
                        }
                        .padding(8.dp),
                )
            }
        }
    }
}

/** Danh sach loi duoi o soan: cham de nhay toi. */
@Composable
fun DiagList(ed: SketchEditor) {
    if (ed.diags.isEmpty()) return
    Column(
        Modifier.fillMaxWidth().heightIn(max = 96.dp).verticalScroll(rememberScrollState())
            .background(MaterialTheme.colorScheme.errorContainer.copy(alpha = 0.35f), RoundedCornerShape(6.dp))
    ) {
        ed.diags.forEach { d ->
            Text(
                "${if (d.error) "✕" else "⚠"} ${d.file}:${d.line}  ${d.msg}",
                fontSize = 12.sp, maxLines = 2,
                color = if (d.error) MaterialTheme.colorScheme.error else Color(0xFFBA7517),
                modifier = Modifier.fillMaxWidth().clickable { ed.jump(d) }.padding(horizontal = 8.dp, vertical = 4.dp),
            )
        }
    }
}

/** Goi y (bam SPACE ap dung goi y co dau ␣) + phim tat ky tu kho go tren dien thoai. */
@Composable
fun KeyBar(ed: SketchEditor) {
    val chipBg = MaterialTheme.colorScheme.surfaceVariant
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        if (ed.suggestions.isNotEmpty()) {
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                ed.suggestions.forEach { s ->
                    Text(
                        s.label + if (s.onSpace) "  ␣" else "",
                        fontFamily = FontFamily.Monospace, fontSize = 13.sp,
                        color = if (s.onSpace) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurface,
                        modifier = Modifier
                            .background(if (s.onSpace) MaterialTheme.colorScheme.primaryContainer else chipBg, RoundedCornerShape(6.dp))
                            .clickable { ed.apply(s) }
                            .padding(horizontal = 10.dp, vertical = 6.dp),
                    )
                }
            }
        }
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            val keys = listOf("⇥" to Completion.INDENT, "◀" to null, "▶" to null, "{" to "{", "}" to "}", "(" to "(", ")" to ")",
                ";" to ";", "\"" to "\"", "<" to "<", ">" to ">", "[" to "[", "]" to "]", "#" to "#", "=" to "=",
                "&" to "&", "|" to "|", "!" to "!", "+" to "+", "-" to "-", "*" to "*", "/" to "/", "_" to "_", "," to ",", "." to ".")
            keys.forEach { (label, ins) ->
                Text(
                    label, fontFamily = FontFamily.Monospace, fontSize = 16.sp, textAlign = TextAlign.Center,
                    modifier = Modifier
                        .background(chipBg, RoundedCornerShape(6.dp))
                        .clickable {
                            when (label) { "◀" -> ed.moveCursor(-1); "▶" -> ed.moveCursor(1); else -> ed.insert(ins!!) }
                        }
                        .widthIn(min = 34.dp)
                        .padding(horizontal = 8.dp, vertical = 6.dp),
                )
            }
        }
    }
}
