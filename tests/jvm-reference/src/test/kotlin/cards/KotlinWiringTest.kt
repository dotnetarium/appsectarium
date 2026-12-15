package cards

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertSame
import org.junit.jupiter.api.Test
import org.springframework.beans.factory.annotation.Qualifier
import org.springframework.context.annotation.AnnotationConfigApplicationContext
import org.springframework.context.annotation.Bean
import org.springframework.context.annotation.Configuration
import org.springframework.context.annotation.Primary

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
    class DefaultCard(val formatter: Formatter)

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
