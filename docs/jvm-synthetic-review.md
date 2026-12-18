# JVM synthetic review check

This check used a two-file fixture with Java and Kotlin Spring-style handlers. It contains one Java handler that returns a fixed string, plus one Java and one Kotlin handler that call a store. The fixture lives outside the repository and requires no framework startup.

The prior [Java audit](java-parity-audit.md) used Spring Petclinic and Fineract. The prior [Kotlin audit](kotlin-parity-audit.md) used Komga, KotlinConf, Ktor samples and other pinned projects. These provide historical coverage context. This check used only the local fixture.

| Result | Before | After |
| --- | ---: | ---: |
| Discovered files | 2 | 2 |
| Parse failures | 0 | 0 |
| Native reviews | 3 | 2 |
| Fast starting IDs | 3 | 2 |
| Standard starting IDs | 3 | 2 |
| Full starting IDs | 3 | 2 |

The removed question was the Java `previewMember()` handler. Its entire body returned the fixed string `"blue"`. The name contained `member`, which previously triggered a state-change review. The two `saveCard()` questions remained. Their calls are visible, while this fixture supplies no authorization context. I left those review questions open. Full can add source checks beyond its starting IDs, so the equal counts do not mean the three efforts perform equal work.

The fix is limited to a method body with a single fixed-string return and no calls. Assignments, additional statements and calls keep their existing review behavior. A Java regression test covers the removed question and a retained store call. All 48 Java tests passed on the updated branch.

Three alternating scan pairs used Release builds, four workers, fresh processes and the same local fixture. The baseline median was 673 ms and the updated median was 679 ms. The largest paired increase was 43 ms. It stayed below the requested one-second recheck threshold. These timings describe this small fixture, not a larger Java or Kotlin application.
