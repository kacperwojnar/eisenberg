// Runs the extension's own fill function (executePlan in extension/sidepanel.js) against a small page and
// checks that every value was entered and reads back. Run: npm ci && node fill.mjs
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { JSDOM } from "jsdom";

const here = path.dirname(fileURLToPath(import.meta.url));
const source = fs.readFileSync(path.join(here, "../../extension/sidepanel.js"), "utf8");

function extract(name) {
  const start = source.indexOf(`function ${name}(`);
  const end = source.indexOf("\n}\n", start);
  if (start < 0 || end < 0) throw new Error(`${name} was not found in sidepanel.js`);
  return source.slice(start, end + 2);
}

const dom = new JSDOM(`<!doctype html>
<form>
  <label>Name</label><input id="name">
  <label>Start</label><input id="start" type="date">
  <label>Fuel</label>
  <select id="fuel">
    <option value="petrol">Benzyna</option>
    <option value="diesel">Diesel</option>
  </select>
  <label>Consent</label><input id="consent" type="checkbox">
  <label>Notes</label><textarea id="notes"></textarea>
  <fieldset><legend>Use</legend>
    <input type="radio" name="use" id="use-private" value="P"><label for="use-private">Private</label>
    <input type="radio" name="use" id="use-business" value="B"><label for="use-business">Business</label>
  </fieldset>
</form>`, { runScripts: "dangerously", pretendToBeVisual: true });
const window = dom.window;
// jsdom has no layout, so every element counts as visible.
window.Element.prototype.getClientRects = () => [{ width: 1, height: 1 }];
const script = window.document.createElement("script");
script.textContent = `${extract("executePlan")}\n${extract("pageHas")}\nwindow.__executePlan = executePlan; window.__pageHas = pageHas;`;
window.document.body.appendChild(script);
const document = window.document;

const step = (property, value, pageText, selector, kind, extra = {}) => ({
  property, value, pageText, selector, frame: 0, step: 1, kind,
  incompleteList: false, shownConditionally: false, optionTexts: [], ...extra
});
const steps = [
  step("name", "Ada Lovelace", "Name", "#name", "text"),
  step("start", "02.01.1990", "Start", "#start", "date"),
  step("fuel", "Benzyna", "Fuel", "#fuel", "choice", { optionTexts: ["Benzyna", "Diesel"] }),
  step("consent", "true", "Consent", "#consent", "boolean"),
  step("notes", "Second line", "Notes", "", "text"),
  step("use", "Business", "Use", "#use-private", "choice", { optionTexts: ["Private", "Business"] })
];

const missing = window.__pageHas(["Name", "Fuel", "Not on this page"]);
const outcome = window.__executePlan(steps);
const values = {
  name: document.querySelector("#name").value,
  start: document.querySelector("#start").value,
  fuel: document.querySelector("#fuel").value,
  consent: document.querySelector("#consent").checked,
  notes: document.querySelector("#notes").value,
  use: document.querySelector("input[name=use]:checked")?.value
};
const failed = outcome.filter((item) => ["not found", "hidden", "not accepted by the page"].includes(item.status));
const expected = { name: "Ada Lovelace", start: "1990-01-02", fuel: "petrol", consent: true, notes: "Second line", use: "B" };
const wrong = Object.entries(expected).filter(([key, value]) => values[key] !== value);
if (failed.length || wrong.length || missing.length !== 1 || missing[0] !== "Not on this page") {
  console.error(JSON.stringify({ outcome, values, missing }, null, 2));
  process.exit(1);
}
console.log("Filled the page: name, start, fuel, consent, notes, use. The missing label was found missing.");
