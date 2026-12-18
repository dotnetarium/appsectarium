package cards;

import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.NoSuchBeanDefinitionException;
import org.springframework.beans.factory.NoUniqueBeanDefinitionException;
import org.springframework.beans.factory.UnsatisfiedDependencyException;
import org.springframework.beans.factory.annotation.Qualifier;
import org.springframework.context.annotation.AnnotationConfigApplicationContext;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.context.annotation.Profile;

import static org.junit.jupiter.api.Assertions.*;

class JavaWiringTest {
    @Configuration(proxyBeanMethods = false)
    static class Formats {
        @Bean(Labels.CARD)
        @Profile("print")
        @Qualifier("paper")
        Formatter plain() { return title -> "[" + title + "]"; }

        @Bean
        @Qualifier("paper")
        Formatter bold() { return title -> "**" + title + "**"; }
    }

    static class Card {
        final Formatter formatter;
        Card(@Qualifier(Labels.CARD) Formatter formatter) { this.formatter = formatter; }
    }

    static class PaperCard {
        PaperCard(@Qualifier("paper") Formatter formatter) {}
    }

    private static AnnotationConfigApplicationContext context(String profile) {
        var context = new AnnotationConfigApplicationContext();
        context.getEnvironment().setActiveProfiles(profile);
        context.register(Formats.class);
        context.refresh();
        return context;
    }

    @Test
    void explicitNameSelectsOneOfTwoImplementations() {
        try (var context = context("print")) {
            assertEquals(2, context.getBeansOfType(Formatter.class).size());
            Card card = context.getAutowireCapableBeanFactory().createBean(Card.class);
            assertSame(context.getBean("card-plain"), card.formatter);
            assertEquals("[A]", card.formatter.format("A"));
        }
    }

    @Test
    void inactiveProfileLeavesTheNamedBeanUnavailable() {
        try (var context = context("screen")) {
            assertEquals(1, context.getBeansOfType(Formatter.class).size());
            var factory = context.getAutowireCapableBeanFactory();
            var failure = assertThrows(UnsatisfiedDependencyException.class, () -> factory.createBean(Card.class));
            assertEquals(NoSuchBeanDefinitionException.class, failure.getCause().getClass());
        }
    }

    @Test
    void aSharedQualifierAloneDoesNotChooseAnImplementation() {
        try (var context = context("print")) {
            var factory = context.getAutowireCapableBeanFactory();
            var failure = assertThrows(UnsatisfiedDependencyException.class, () -> factory.createBean(PaperCard.class));
            var ambiguity = assertInstanceOf(NoUniqueBeanDefinitionException.class, failure.getCause());
            assertEquals(2, ambiguity.getNumberOfBeansFound());
        }
    }
}
