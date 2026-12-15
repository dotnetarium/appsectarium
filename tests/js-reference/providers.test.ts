import "reflect-metadata";
import assert from "node:assert/strict";
import test from "node:test";
import { Inject, Injectable, Module } from "@nestjs/common";
import { NestFactory } from "@nestjs/core";
import { CARD } from "./index.js";

const alias = Symbol("formatter");
const other = Symbol("formatter");
const prefix = Symbol("prefix");

@Injectable()
class Plain {
  format(title: string) { return `[${title}]`; }
}

@Module({
  providers: [
    Plain,
    { provide: alias, useExisting: Plain },
    { provide: other, useClass: Plain },
    { provide: prefix, useValue: "Card" },
    {
      provide: CARD,
      inject: [prefix, alias],
      useFactory: (name: string, formatter: Plain) => (title: string) => `${name} ${formatter.format(title)}`,
    },
  ],
  exports: [Plain, alias, other, CARD],
})
class Formats {}

@Injectable()
class Card {
  constructor(@Inject(CARD) readonly caption: (title: string) => string) {}
}

@Module({ imports: [Formats], providers: [Card] })
class Cards {}

test("an exported factory uses its injected arguments in declaration order", async (t) => {
  const context = await NestFactory.createApplicationContext(Cards, { logger: false, abortOnError: false });
  t.after(() => context.close());
  assert.equal(context.get(Card).caption("A"), "Card [A]");
  assert.equal(context.get(Card).caption("B"), "Card [B]");
});

test("equal symbol descriptions have different identities and only useExisting shares the instance", async (t) => {
  const context = await NestFactory.createApplicationContext(Cards, { logger: false, abortOnError: false });
  t.after(() => context.close());
  assert.equal(context.get(alias), context.get(Plain));
  assert.notEqual(context.get(other), context.get(Plain));
  assert.throws(() => context.get(Symbol("formatter")), /could not find/i);
});
