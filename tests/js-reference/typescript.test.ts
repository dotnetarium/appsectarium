import assert from "node:assert/strict";
import test from "node:test";
import * as labels from "./index.js";
import type { Style } from "./index.js";

test("a type-only export has no runtime property", () => {
  const style: Style = labels.defaultStyle;
  const name: "card-plain" = labels.CARD;
  assert.equal(name, `card-${style}`);
  assert.equal(Object.hasOwn(labels, "Style"), false);
});

test("as const preserves the narrow type without freezing an aliased object", () => {
  const card = { title: "A" } as const;
  const alias: { title: string } = card;
  alias.title = "B";
  const narrow: "A" = card.title;
  assert.equal(narrow, "B");
  assert.equal(Object.isFrozen(card), false);
});

test("satisfies checks the object shape without adding the missing default", () => {
  const input = { title: "A" } satisfies Parameters<typeof labels.caption>[0];
  assert.equal(Object.hasOwn(input, "color"), false);
  assert.equal(labels.caption(input), "blue A");
});

function label(title: string): string;
function label(index: number): string;
function label(value: string | number) {
  return typeof value === "string" ? `title-${value}` : `index-${value}`;
}

test("two signatures share a single implementation that branches on the runtime argument", () => {
  assert.equal(label("1"), "title-1");
  assert.equal(label(1), "index-1");
  assert.equal(label("2"), "title-2");
});

test("a widened string can equal a literal at runtime without having its type", () => {
  const known: "card-plain" = labels.CARD;
  const computed: string = ["card", labels.defaultStyle].join("-");
  // @ts-expect-error A computed string is not assignable to the exact literal type.
  const sameText: "card-plain" = computed;
  assert.equal(sameText, known);
});
