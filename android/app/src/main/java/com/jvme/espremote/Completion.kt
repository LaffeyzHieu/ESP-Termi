package com.jvme.espremote

import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue

/**
 * Goi y khi go code (khong can "language server", chi la bang mau + vai quy tac):
 *  - Go "{", "(", "[", "\"", hoac "<" sau #include -> goi y phan dong; bam SPACE de ap dung.
 *  - Go dau tu khoa ("#in", "if", "Serial.pr"...) -> goi y snippet; SPACE ap dung goi y dau tien
 *    khi chac chan (vd "#in", "if" dung nguyen tu), con lai thi cham vao goi y.
 *  - Enter tu thut dong; go "}" tren dong trong tu lui vao.
 */
data class Suggestion(val label: String, val onSpace: Boolean, val apply: (TextFieldValue) -> TextFieldValue)

object Completion {
    const val INDENT = "  "

    /** trigger: chu go vao; body: \n = xuong dong giu thut le, \t = them 1 muc thut, $0 = vi tri con tro. */
    private data class Snippet(val trigger: String, val label: String, val body: String, val spaceOnExact: Boolean = true)

    private val SNIPPETS = listOf(
        Snippet("#include", "#include <…>", "#include <$0>"),
        Snippet("#include", "#include \"…\"", "#include \"$0\""),
        Snippet("#define", "#define", "#define $0"),
        Snippet("#if", "#if", "#if $0"),
        Snippet("#ifdef", "#ifdef … #endif", "#ifdef $0\n\n#endif"),
        Snippet("#ifndef", "#ifndef … #endif", "#ifndef $0\n\n#endif"),
        Snippet("#endif", "#endif", "#endif$0"),
        Snippet("#pragma", "#pragma once", "#pragma once\n$0"),
        Snippet("if", "if (…) { }", "if ($0) {\n\t\n}"),
        Snippet("else", "else { }", "else {\n\t$0\n}"),
        Snippet("else", "else if (…) { }", "else if ($0) {\n\t\n}"),
        Snippet("for", "for (int i …) { }", "for (int i = 0; i < $0; i++) {\n\t\n}"),
        Snippet("while", "while (…) { }", "while ($0) {\n\t\n}"),
        Snippet("switch", "switch (…) { case }", "switch ($0) {\n\tcase 0:\n\t\tbreak;\n}"),
        Snippet("void", "void setup() { }", "void setup() {\n\t$0\n}", spaceOnExact = false),
        Snippet("void", "void loop() { }", "void loop() {\n\t$0\n}", spaceOnExact = false),
        Snippet("Serial.begin", "Serial.begin(115200);", "Serial.begin(115200);$0"),
        Snippet("Serial.println", "Serial.println(…);", "Serial.println($0);"),
        Snippet("Serial.print", "Serial.print(…);", "Serial.print($0);"),
        Snippet("Serial.printf", "Serial.printf(\"…\\n\");", "Serial.printf(\"$0\\n\");"),
        Snippet("Serial.available", "Serial.available()", "Serial.available()$0"),
        Snippet("pinMode", "pinMode(…, OUTPUT);", "pinMode($0, OUTPUT);"),
        Snippet("digitalWrite", "digitalWrite(…, HIGH);", "digitalWrite($0, HIGH);"),
        Snippet("digitalRead", "digitalRead(…)", "digitalRead($0)"),
        Snippet("analogRead", "analogRead(…)", "analogRead($0)"),
        Snippet("analogWrite", "analogWrite(…, …);", "analogWrite($0, 0);"),
        Snippet("delay", "delay(…);", "delay($0);"),
        Snippet("millis", "millis()", "millis()$0"),
        Snippet("return", "return …;", "return $0;", spaceOnExact = false),
    )

    private val PAIRS = mapOf('{' to "}", '(' to ")", '[' to "]", '"' to "\"")
    private val TOKEN_RX = Regex("(#?[A-Za-z_][A-Za-z0-9_.]*)$")

    /** Thut le cua dong chua vi tri pos. */
    fun lineIndent(text: String, pos: Int): String {
        val start = text.lastIndexOf('\n', (pos - 1).coerceAtLeast(0)).let { if (pos == 0) 0 else it + 1 }
        return text.substring(start).takeWhile { it == ' ' || it == '\t' }
    }

    /** Thay [from, to) bang body (\n, \t, $0) -> TextFieldValue moi voi con tro dat o $0. */
    private fun expand(v: TextFieldValue, from: Int, to: Int, body: String): TextFieldValue {
        val base = lineIndent(v.text, from)
        val s = body.replace("\t", INDENT).replace("\n", "\n$base")
        val cursor = s.indexOf("$0").let { if (it < 0) s.length else it }
        val ins = s.replace("$0", "")
        val text = v.text.substring(0, from) + ins + v.text.substring(to)
        return TextFieldValue(text, TextRange(from + cursor))
    }

    /**
     * Goi y cho trang thai hien tai. lastTyped = ky tu vua go (null neu khong phai go 1 ky tu).
     */
    fun suggest(v: TextFieldValue, lastTyped: Char?): List<Suggestion> {
        if (!v.selection.collapsed) return emptyList()
        val c = v.selection.start
        val text = v.text
        val before = text.substring(0, c)

        // 1) Vua go dau mo ngoac -> goi y dau dong.
        if (lastTyped != null) {
            val includeAngle = lastTyped == '<' && before.trimEnd('<').trimEnd().endsWith("#include")
            val close = if (includeAngle) ">" else PAIRS[lastTyped]
            if (close != null) {
                if (lastTyped == '{') {
                    return listOf(Suggestion("{ ↵ }", true) { cur ->
                        val ind = lineIndent(cur.text, c)
                        val ins = "\n$ind$INDENT\n$ind}"
                        TextFieldValue(cur.text.substring(0, c) + ins + cur.text.substring(c), TextRange(c + 1 + ind.length + INDENT.length))
                    })
                }
                val label = "$lastTyped … $close"
                return listOf(Suggestion(label, true) { cur ->
                    TextFieldValue(cur.text.substring(0, c) + close + cur.text.substring(c), TextRange(c))
                })
            }
        }

        // 2) Dang go 1 tu -> snippet.
        val token = TOKEN_RX.find(before)?.value ?: return emptyList()
        if (token.length < 2) return emptyList()
        // "#" chi tinh khi dung dau dong (tranh "a#b").
        if (token.startsWith("#") && before.substring(0, c - token.length).substringAfterLast('\n').isNotBlank()) return emptyList()
        val from = c - token.length
        val matches = SNIPPETS.filter { it.trigger.startsWith(token) && !(it.trigger == token && it.body == "$token$0") }
            .sortedWith(compareBy({ it.trigger != token }, { it.trigger.length }))
            .take(4)
        if (matches.isEmpty()) return emptyList()
        return matches.mapIndexed { i, sn ->
            val sure = i == 0 && when {
                token.startsWith("#") -> token.length >= 3
                token == sn.trigger -> sn.spaceOnExact
                token.contains('.') -> true                                  // "Serial.pri" + space: chac chan dang goi ham
                else -> matches.size == 1 && token.length >= 4                // "dela" -> delay(); "digi" (2 goi y) thi khong
            }
            Suggestion(sn.label, sure) { cur -> expand(cur, from, c, sn.body) }
        }
    }

    /**
     * Xu ly sau khi go: Enter -> thut le; "}" tren dong trong -> lui vao.
     * Tra ve gia tri da chinh, hoac null neu khong lam gi.
     */
    fun afterType(old: TextFieldValue, v: TextFieldValue, typed: Char): TextFieldValue? {
        val c = v.selection.start
        if (typed == '\n') {
            val prevEnd = c - 1
            val ind = lineIndent(v.text, prevEnd)
            val opener = v.text.substring(0, prevEnd).trimEnd(' ').lastOrNull() == '{'
            val extra = if (opener) INDENT else ""
            // "{|}" + Enter -> "{\n  |\n}"
            if (opener && v.text.getOrNull(c) == '}') {
                val ins = "$ind$extra\n$ind"
                return TextFieldValue(v.text.substring(0, c) + ins + v.text.substring(c), TextRange(c + ind.length + extra.length))
            }
            if (ind.isEmpty() && extra.isEmpty()) return null
            return TextFieldValue(v.text.substring(0, c) + ind + extra + v.text.substring(c), TextRange(c + ind.length + extra.length))
        }
        if (typed == '}') {
            val lineStart = v.text.lastIndexOf('\n', c - 2) + 1
            val beforeBrace = v.text.substring(lineStart, c - 1)
            if (beforeBrace.isNotEmpty() && beforeBrace.isBlank() && beforeBrace.length >= INDENT.length) {
                val cut = INDENT.length
                return TextFieldValue(v.text.substring(0, c - 1 - cut) + v.text.substring(c - 1), TextRange(c - cut))
            }
        }
        return null
    }
}
