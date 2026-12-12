import test from "node:test";
import assert from "node:assert/strict";
import worker, { QuizBudget } from "./index.mjs";

function ledger(record) {
  const storage = {
    transaction: fn => fn(storage),
    get: () => record,
    put: (_, next) => { record = next; },
  };
  return new QuizBudget({ storage });
}

test("the 501st reservation is denied, Pacific midnight resets even during DST", async t => {
  t.mock.timers.enable({ apis: ["Date"], now: Date.parse("2026-07-02T06:00:00Z") });
  const budget = ledger();
  for (let i = 0; i < 500; i++) {
    assert.equal((await budget.fetch()).status, 204);
    t.mock.timers.tick(5000);
  }
  const denied = await budget.fetch();
  assert.equal(denied.status, 429);
  assert.equal(denied.headers.get("X-Quiz-Limit"), "day");
  t.mock.timers.setTime(Date.parse("2026-07-02T07:00:00Z"));
  assert.equal((await budget.fetch()).status, 204);
});

test("carry forward prior UTC usage and keep the rolling minute across winter midnight", async t => {
  t.mock.timers.enable({ apis: ["Date"], now: Date.parse("2026-12-12T07:59:59Z") });
  const budget = ledger({ day: "2026-12-12", used: 485 });
  for (let i = 0; i < 15; i++) assert.equal((await budget.fetch()).status, 204);
  assert.equal((await budget.fetch()).headers.get("X-Quiz-Limit"), "day");
  t.mock.timers.tick(1000);
  assert.equal((await budget.fetch()).headers.get("X-Quiz-Limit"), "minute");
  t.mock.timers.tick(59000);
  assert.equal((await budget.fetch()).status, 204);
});

test("missing credentials cannot reserve quota", async () => {
  const res = await worker.fetch(new Request("https://example.org/reserve", { method: "POST" }), {});
  assert.equal(res.status, 401);
});

test("an unreadable ledger fails closed", async () => {
  const budget = ledger({ day: "2026-12-12", used: null });
  assert.equal((await budget.fetch()).status, 503);
});
