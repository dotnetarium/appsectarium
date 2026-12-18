package cards;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import javax.tools.Diagnostic;
import javax.tools.DiagnosticCollector;
import javax.tools.JavaFileObject;
import javax.tools.ToolProvider;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

import static org.junit.jupiter.api.Assertions.*;

class JavaCompilerTest {
    @TempDir Path directory;

    private List<Diagnostic<? extends JavaFileObject>> compile(String labels, String card) throws IOException {
        var compiler = ToolProvider.getSystemJavaCompiler();
        assertNotNull(compiler, "Run these tests with a JDK");
        var diagnostics = new DiagnosticCollector<JavaFileObject>();
        try (var files = compiler.getStandardFileManager(diagnostics, null, null)) {
            var sources = List.of(
                Files.writeString(directory.resolve("Labels.java"), labels),
                Files.writeString(directory.resolve("Card.java"), card));
            var options = List.of("-proc:none", "--release", "17", "-d", directory.toString());
            boolean ok = compiler.getTask(null, files, diagnostics, options, null,
                files.getJavaFileObjectsFromPaths(sources)).call();
            var errors = diagnostics.getDiagnostics().stream()
                .filter(d -> d.getKind() == Diagnostic.Kind.ERROR).toList();
            assertEquals(ok, errors.isEmpty());
            return errors;
        }
    }

    private static final String CARD = """
        package example;
        @interface Style { String value(); }
        @Style("card-" + Labels.NAME)
        class Card {}
        """;

    @Test
    void concatenatedConstantIsLegalInAnAnnotation() throws IOException {
        var errors = compile("""
            package example;
            class Labels { static final String NAME = "pl" + "ain"; }
            """, CARD);
        assertTrue(errors.isEmpty(), errors.toString());
    }

    @Test
    void finalValueInitializedByACallIsNotACompileTimeConstant() throws IOException {
        var errors = compile("""
            package example;
            class Labels {
                static String name() { return "plain"; }
                static final String NAME = name();
            }
            """, CARD);
        assertEquals(1, errors.size(), errors.toString());
        var error = errors.get(0);
        assertEquals("compiler.err.attribute.value.must.be.constant", error.getCode());
        assertEquals(directory.resolve("Card.java"), Path.of(error.getSource().toUri()));
        assertEquals(3, error.getLineNumber());
    }
}
