package cards;

import cards.alternate.Labels;
import org.junit.jupiter.api.Test;

import static org.junit.jupiter.api.Assertions.assertEquals;

class JavaValuesTest {
    private static final String STYLE = "plain";
    private static final String CAPTION = "card-" + STYLE;

    @Test
    void localClassImportedAndQualifiedNamesHaveDifferentOwners() {
        String STYLE = "local";
        assertEquals("local", STYLE);
        assertEquals("plain", JavaValuesTest.STYLE);
        assertEquals("card-plain", CAPTION);
        assertEquals("bold", Labels.STYLE);
        assertEquals("plain", cards.Labels.STYLE);
    }

    private record Card(String title, String color) {
        Card withTitle(String title) { return new Card(title, color); }
        String caption() { return color + " " + title; }
    }

    private static Card card(boolean alternate, String title) {
        final String color = alternate ? "red" : "blue";
        return new Card(title, color);
    }

    @Test
    void recordCopyChangesTheTitleAndRetainsTheOriginalColor() {
        String title = "A";
        Card first = card(false, title);
        title = "B";
        Card copy = first.withTitle(title);
        assertEquals("A", first.title());
        assertEquals("blue A", first.caption());
        assertEquals("blue B", copy.caption());
        assertEquals("red B", card(true, title).caption());
    }

    private static String label(String title) { return "title-" + title; }
    private static String label(int index) { return "index-" + index; }

    @Test
    void sameArityOverloadsAndRepeatedCallsKeepTheirOwnArguments() {
        assertEquals("title-1", label("1"));
        assertEquals("index-1", label(1));
        assertEquals("title-2", label("2"));
    }
}
