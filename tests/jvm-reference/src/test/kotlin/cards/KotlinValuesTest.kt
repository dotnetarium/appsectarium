package cards

import cards.alternate.Labels as OtherLabels
import cards.emphasis.Labels as Emphasis
import cards.standard.Labels.CARD as DefaultCard
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test

internal const val STYLE = "plain"
internal const val CARD = "card-$STYLE"

private fun cardLabel(title: String): String {
    val copy = title
    return "card-$copy"
}

private fun styledLabel(title: String, color: String = STYLE) = "$color $title"

class KotlinValuesTest {
    private fun caption(style: String) = "card-$style"

    @Test
    fun helperResultsBelongToEachCall() {
        assertEquals("card-A/card-B", cardLabel("A") + "/" + cardLabel(title = "B"))
        assertEquals("plain A/red B", styledLabel("A") + "/" + styledLabel(color = "red", title = "B"))
    }

    @Test
    fun qualifiedAndAliasedKotlinConstants() {
        assertEquals("card-plain", DefaultCard)
        assertEquals("card-bold", Emphasis.CARD)
        assertEquals("card-bold", cards.emphasis.Labels.CARD)
        val DefaultCard = "local"
        assertEquals("local", DefaultCard)
    }

    @Test
    fun templatesConcatenationAndAlias() {
        assertEquals("card-plain", CARD)
        assertEquals("card-" + STYLE, CARD)
        assertEquals(Labels.CARD, caption(Labels.STYLE))
        assertEquals("card-bold", caption(OtherLabels.STYLE))
    }

    @Test
    fun bracedTemplatesUseLocalValuesAndRespectEscapedDollarSigns() {
        val STYLE = "local"
        assertEquals("card-local!", "card-${STYLE}!")
        assertEquals("card-plain", "card-${cards.STYLE}")
        assertEquals("card-" + '$' + "STYLE", "card-\$STYLE")
        assertEquals("card-local", """card-$STYLE""")
    }

    @Test
    fun ordinaryAndRawStringsTreatBackslashesDifferently() {
        assertEquals("★\n\\n-plain", "\u2605\n\\n-$STYLE")
        assertEquals("\\n-plain", """\n-$STYLE""")
        assertEquals("\\plain", """\$STYLE""")
    }

    private data class Card(val title: String, val color: String = "blue") {
        val caption get() = "$color $title"
    }

    private fun label(color: String = STYLE, title: String, suffix: String = "!") =
        "$color $title$suffix"

    @Test
    fun namedCallsFollowTheDeclarationIncludingNonTrailingDefaults() {
        assertEquals("plain A!", label(title = "A"))
        assertEquals("red B?", label(suffix = "?", title = "B", color = "red"))
        assertEquals("blue C!", label(color = "blue", "C"))
        assertEquals("blue D", Card(title = "D").caption)
        assertEquals("red E", Card(color = "red", title = "E").caption)
    }

    @Test
    fun namedArgumentsDefaultsAndCopy() {
        val first = Card(title = "A")
        val second = first.copy(title = "B")
        val third = Card(color = "red", title = "C")
        assertEquals("blue A", first.caption)
        assertEquals("blue B", second.caption)
        assertEquals("red C", third.caption)
    }

    @Test
    fun successiveCopiesKeepValuesFromTheirOwnReceiver() {
        val first = Card(title = "A", color = "red")
        val second = first.copy(title = "B")
        val third = second.copy(color = "green")
        assertEquals("red A", first.caption)
        assertEquals("red B", second.caption)
        assertEquals("green B", third.caption)
        assertEquals("red C", second.copy("C").caption)
        assertEquals("red B", second.copy().caption)
    }

    private fun colors(flag: Boolean): List<String> {
        val common = if (flag) "blue" else "blue"
        val choice = if (flag) "red" else "blue"
        val values = mutableListOf(common)
        listOf("", choice).forEach {
            if (it.isEmpty()) return@forEach
            values.add(it)
        }
        return values
    }

    @Test
    fun copiedTitleSurvivesAWriteAndAShadowedName() {
        var title = "A"
        val copy = title
        title = "B"
        run {
            var title = "inner"
            title += "!"
            assertEquals("inner!", title)
        }
        assertEquals("A", copy)
        assertEquals("B", title)
    }

    @Test
    fun equalAndDifferentAlternativesAndLocalReturn() {
        assertEquals(listOf("blue", "red"), colors(true))
        assertEquals(listOf("blue", "blue"), colors(false))
    }
}
