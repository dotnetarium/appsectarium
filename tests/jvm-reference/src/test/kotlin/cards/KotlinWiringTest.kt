package cards

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertSame
import org.junit.jupiter.api.Test
import org.springframework.beans.factory.annotation.Qualifier
import org.springframework.context.annotation.AnnotationConfigApplicationContext
import org.springframework.context.annotation.Bean
import org.springframework.context.annotation.Configuration

class KotlinWiringTest {
    class Plain : Formatter {
        override fun format(title: String) = "[$title]"
    }

    @Configuration(proxyBeanMethods = false)
    class Formats {
        @Bean(name = [CARD])
        fun plain(): Formatter = Plain()

        @Bean
        fun bold(): Formatter = Formatter { title -> "**$title**" }
    }

    class Card(@param:Qualifier(Labels.CARD) val formatter: Formatter)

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
