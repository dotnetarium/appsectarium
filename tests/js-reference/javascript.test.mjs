import assert from "node:assert/strict";
import test from "node:test";
import alternative from "./alternate.cjs";
import { activeStyle, caption, defaultStyle as style, selectStyle } from "./dist/index.js";
import { STYLE } from "./dist/labels.js";

test("an inner name can shadow a re-export without changing either module", () => {
  const display = (style) => `card-${style}`;
  assert.equal(display(alternative.STYLE), "card-bold");
  assert.equal(style, STYLE);
  assert.equal("card-" + style, "card-plain");
});

test("a re-exported ES binding changes while its earlier copy stays fixed", (t) => {
  t.after(() => selectStyle("plain"));
  const snapshot = activeStyle;
  selectStyle("bold");
  assert.equal(activeStyle, "bold");
  assert.equal(snapshot, "plain");
});

test("a destructured default applies to undefined, while null is an explicit value", () => {
  assert.equal(caption({ title: "A" }), "blue A");
  assert.equal(caption({ color: undefined, title: "B" }), "blue B");
  assert.equal(caption({ title: "C", color: null }), "null C");
});

test("ordered spreads replace top-level fields and share nested objects", () => {
  const card = { title: "A", palette: { color: "blue" } };
  const copy = { ...card, title: "B" };
  copy.palette.color = "red";
  assert.equal(card.title, "A");
  assert.equal(copy.title, "B");
  assert.equal(card.palette.color, "red");
  assert.equal({ title: "C", ...card }.title, "A");
});

test("a getter observes the receiver at the read while a destructured copy does not", () => {
  const card = { title: "A", get text() { return caption(this); } };
  const { text } = card;
  card.title = "B";
  assert.equal(text, "blue A");
  assert.equal(card.text, "blue B");
});

test("branch choices and callback returns keep their own scope", () => {
  function colors(flag) {
    const common = flag ? "blue" : "blue";
    const choice = flag ? "red" : "blue";
    return [common, ...["", choice].filter(value => value !== "")];
  }
  assert.deepEqual(colors(true), ["blue", "red"]);
  assert.deepEqual(colors(false), ["blue", "blue"]);
});

test("an awaited read can observe a later write while a captured scalar stays fixed", async () => {
  const card = { title: "A" };
  const first = Promise.resolve(card.title).then(title => caption({ title }));
  const second = Promise.resolve().then(() => caption(card));
  card.title = "B";
  assert.deepEqual(await Promise.all([first, second]), ["blue A", "blue B"]);
});
