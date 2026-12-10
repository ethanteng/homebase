const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");

test("savings are net of the one-time license at each time horizon", async () => {
  const { estimateSavings } = await import("./savings-math.mjs");
  assert.deepEqual(estimateSavings(23988 + 7188), {yearOne: 21276, yearThree: 83628, yearFive: 145980, breakEvenMonths: 4});
  assert.deepEqual(estimateSavings(2388), {yearOne: -7512, yearThree: -2736, yearFive: 2040, breakEvenMonths: 50});
  assert.deepEqual(estimateSavings(0), {yearOne: -9900, yearThree: -9900, yearFive: -9900, breakEvenMonths: null});
  assert.throws(() => estimateSavings(-1), RangeError);
});

test("checking, unchecking and clearing subscriptions updates the actual displayed values", async () => {
  const { estimateSavings } = await import("./savings-math.mjs");
  const element = () => ({ textContent: "", events: {}, addEventListener(name, fn) { this.events[name] = fn; }, focus() { this.focused = true; } });
  const plans = [23988, 7188, 2388].map(annualCents => ({...element(), checked: annualCents === 23988, dataset: {annualCents: String(annualCents)}}));
  const ids = Object.fromEntries(["savings-clear","savings-period","savings-total","savings-message","annual-spend","year-saving-label","year-saving","five-year-label","five-year-saving"].map(id => [id, element()]));
  ids.savings = {querySelectorAll: () => plans};
  const document = {getElementById: id => ids[id]};
  const script = fs.readFileSync(__dirname+"/savings.js","utf8").replace(/^import .*\n/, "");
  vm.runInNewContext(script, {document, window: element(), estimateSavings, Intl, Number, Math});
  assert.equal(ids["savings-total"].textContent, "$620.64");
  assert.equal(ids["savings-clear"].disabled, false);
  assert.equal(ids["savings-message"].textContent, "Break even in about 5 months.");
  assert.equal(ids["annual-spend"].textContent, "$239.88");
  assert.equal(ids["year-saving"].textContent, "$140.88");
  plans[1].checked = true; plans[1].events.change();
  assert.equal(ids["savings-total"].textContent, "$836.28");
  assert.equal(ids["five-year-saving"].textContent, "$1,459.80");
  plans[0].checked = false; plans[0].events.change();
  assert.equal(ids["year-saving-label"].textContent, "First-year additional cost");
  plans[1].checked = false; plans[1].events.change();
  plans[2].checked = true; plans[2].events.change();
  assert.equal(ids["savings-period"].textContent, "Additional cost over 3 years");
  assert.equal(ids["savings-total"].textContent, "$27.36");
  ids["savings-clear"].events.click();
  assert.equal(ids["savings-total"].textContent, "—");
  assert.ok(plans.every(p => !p.checked));
  assert.equal(plans[0].focused, true);
});
