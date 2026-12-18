package cards

import cards.standard.Labels as Standard
import cards.standard.Labels.CARD as TITLE
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertSame
import org.junit.jupiter.api.Test
import org.springframework.beans.factory.annotation.Qualifier
import org.springframework.context.annotation.AnnotationConfigApplicationContext
import org.springframework.context.annotation.Bean
import org.springframework.context.annotation.Configuration
import org.springframework.context.annotation.Primary
import org.springframework.context.annotation.Profile

private const val TITLE = "local"

class KotlinWiringTest {
    class Plain : Formatter {
        override fun format(title: String) = "[$title]"
    }

    @Configuration(proxyBeanMethods = false)
    class Formats {
        @Bean(name = [CARD, "simple"])
        fun plain(): Formatter = Plain()

        @Bean
        @Primary
        fun bold(): Formatter = Formatter { title -> "**$title**" }
    }

    class Card(@param:Qualifier(Labels.CARD) val formatter: Formatter)

    class AliasCard(@param:Qualifier("simple") val formatter: Formatter)
    class NamedCard(@param:Qualifier(Standard.CARD) val formatter: Formatter)
    class ImportedCard(@param:Qualifier(TITLE) val formatter: Formatter)
    object Nested {
        const val TITLE = "member"
        class LocalCard(@param:Qualifier(TITLE) val formatter: Formatter)
    }
    class DefaultCard(val formatter: Formatter)

    @Test
    fun kotlinConstantAndAliasReferToOneFactory() {
        AnnotationConfigApplicationContext(Formats::class.java, NamedCard::class.java, AliasCard::class.java)
            .use { context ->
                val card = context.getBean(NamedCard::class.java)
                assertSame(context.getBean(AliasCard::class.java).formatter, card.formatter)
                assertFalse(context.containsBean("plain"))
            }
    }

    @Configuration(proxyBeanMethods = false)
    class OptionalFormats {
        @Profile("cards")
        @Bean("optional")
        fun optionalFormatter(): Formatter = Plain()
    }

    @Test
    fun qualifierUsesTheVisibleDeclaration() {
        fun qualifier(type: Class<*>) = type.declaredConstructors.single().parameters.single()
            .getAnnotation(Qualifier::class.java).value
        assertEquals("card-plain", qualifier(ImportedCard::class.java))
        assertEquals("member", qualifier(Nested.LocalCard::class.java))
    }

    @Test
    fun activationDependsOnTheProfile() {
        for (enabled in listOf(false, true)) {
            AnnotationConfigApplicationContext().use { context ->
                context.environment.setActiveProfiles(if (enabled) "cards" else "other")
                context.register(OptionalFormats::class.java)
                context.refresh()
                assertEquals(enabled, context.containsBean("optional"))
            }
        }
    }

    @Test
    fun aliasSelectsTheSameBeanWhileUnqualifiedInjectionUsesPrimary() {
        AnnotationConfigApplicationContext(Formats::class.java, AliasCard::class.java, DefaultCard::class.java)
            .use { context ->
                val alias = context.getBean(AliasCard::class.java)
                val default = context.getBean(DefaultCard::class.java)
                assertSame(context.getBean(CARD), alias.formatter)
                assertSame(context.getBean("bold"), default.formatter)
                assertEquals("**B**", default.formatter.format("B"))
            }
    }

    @Test
    fun javaConstantSelectsKotlinBeanByItsTemplateName() {
        AnnotationConfigApplicationContext(Formats::class.java, Card::class.java).use { context ->
            assertEquals(2, context.getBeansOfType(Formatter::class.java).size)
            val card = context.getBean(Card::class.java)
            assertSame(context.getBean("card-plain"), card.formatter)
            assertEquals("[A]", card.formatter.format("A"))
        }
    }
}
