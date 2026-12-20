const records = document.getElementById("records");
const status = document.getElementById("status");
const fill = document.getElementById("fill");
const account = document.getElementById("account");

let selected = null;

async function apiBase() {
  const stored = await chrome.storage.sync.get({ apiBase: "" });
  const base = String(stored.apiBase || "").replace(/\/+$/, "");
  if (!base) throw new Error("The API address is not known yet. Set the website address in the extension options, then open the website once.");
  return base;
}

async function authHeaders(json) {
  const stored = await chrome.storage.local.get({ token: "" });
  const headers = {};
  if (json) headers["Content-Type"] = "application/json";
  if (stored.token) headers.Authorization = "Bearer " + stored.token;
  return headers;
}

/** Calls the API. A network failure becomes a sentence instead of a TypeError. */
async function call(path, { method = "GET", body } = {}) {
  const base = await apiBase();
  try {
    return await fetch(base + path, {
      method,
      headers: await authHeaders(body !== undefined),
      body: body === undefined ? undefined : JSON.stringify(body)
    });
  } catch {
    throw new Error(`The API is not reachable at ${base}. Open the eisenberg website once, or set the address in the extension options.`);
  }
}

async function errorText(response) {
  const text = (await response.text().catch(() => "")).trim();
  if (text) {
    try {
      const body = JSON.parse(text);
      return body.message || body.detail || body.title || text;
    } catch {
      return text.replace(/^"|"$/g, "");
    }
  }
  return `The API answered ${response.status}.`;
}

function show(text) {
  status.textContent = text;
}

function formKey(address) {
  try {
    const url = new URL(address);
    return (url.origin + url.pathname).replace(/\/+$/, "").toLowerCase();
  } catch {
    return String(address || "").toLowerCase();
  }
}

async function activeTab() {
  const tabs = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  return tabs.find((item) => item.url && /^https?:/i.test(item.url)) || null;
}

async function load() {
  records.replaceChildren();
  selected = null;
  fill.disabled = true;
  let response;
  try {
    response = await call("/form-instances");
  } catch (error) {
    show(error.message);
    return;
  }
  if (response.status === 401) {
    account.textContent = "Open the eisenberg website and sign in. This extension uses that account.";
    show("Sign in on the website first.");
    return;
  }
  if (response.status === 403) {
    show("Filling is for a user account. Switch to the user on the website.");
    return;
  }
  if (!response.ok) {
    show(await errorText(response));
    return;
  }
  const me = await call("/me").catch(() => null);
  if (me?.ok) account.textContent = "Signed in as " + (await me.json()).email;

  const instances = (await response.json()).instances || [];
  if (instances.length === 0) {
    show("No records yet. Import documents on the website, or add a record there.");
    return;
  }
  const tab = await activeTab();
  const here = tab ? formKey(tab.url) : "";
  const groups = new Map();
  for (const instance of instances) {
    const key = `${instance.organizationName}\u0000${instance.formAddress}`;
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(instance);
  }
  const ordered = [...groups.values()].sort((left, right) =>
    Number(formKey(right[0].formAddress) === here) - Number(formKey(left[0].formAddress) === here));
  for (const items of ordered) {
    const first = items[0];
    const heading = document.createElement("h2");
    const matches = here && formKey(first.formAddress) === here;
    heading.className = matches ? "here" : "";
    heading.textContent = `${first.organizationName} · ${first.formAddress}${matches ? " (the open page)" : ""}${first.frozen ? " · being updated" : ""}`;
    records.appendChild(heading);
    for (const instance of items) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "record";
      button.setAttribute("aria-pressed", "false");
      button.textContent = instance.label || instance.typeName;
      const detail = document.createElement("small");
      detail.textContent = instance.subclassName || instance.typeName;
      button.appendChild(detail);
      button.addEventListener("click", () => {
        selected = instance;
        for (const other of records.querySelectorAll("button.record")) other.setAttribute("aria-pressed", "false");
        button.setAttribute("aria-pressed", "true");
        fill.disabled = false;
        show(instance.frozen && instance.freezeMode !== "warn" ? "This form is being updated. Filling is paused until the new model is published." : "");
      });
      records.appendChild(button);
    }
  }
  show("");
}

async function reportChange(organizationId, formId, text) {
  if (!formId) return false;
  const response = await call("/form-changes", { method: "POST", body: { organizationId, formId, text } }).catch(() => null);
  return !!response?.ok;
}

/** Which step of a multi-step form is open: the step whose labels the page shows best. */
function currentStep(steps, missing) {
  const byStep = new Map();
  for (const step of steps) {
    if (step.shownConditionally || !step.pageText) continue;
    const number = step.step || 1;
    if (!byStep.has(number)) byStep.set(number, { labels: 0, found: 0 });
    const entry = byStep.get(number);
    entry.labels++;
    if (!missing.includes(step.pageText)) entry.found++;
  }
  let best = { number: steps[0]?.step || 1, share: byStep.size === 0 ? 1 : 0 };
  for (const [number, entry] of [...byStep.entries()].sort((a, b) => a[0] - b[0])) {
    const share = entry.found / entry.labels;
    if (share > best.share) best = { number, share };
  }
  return best;
}

async function send(target, method, params) {
  return chrome.debugger.sendCommand(target, method, params);
}

async function evaluate(target, fn, argument) {
  const result = await send(target, "Runtime.evaluate", {
    expression: `(${fn})(${JSON.stringify(argument)})`,
    returnByValue: true
  });
  if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description || "The page refused the script.");
  return result.result?.value;
}

/** Computer use: the model looks at a screenshot and returns a point; the extension clicks it and, for a text field, types. */
async function fillFromScreen(target, step) {
  if (!step.pageText) return null;
  const ratio = (await evaluate(target, () => window.devicePixelRatio || 1, null)) || 1;
  const shot = await send(target, "Page.captureScreenshot", { format: "jpeg", quality: 70 });
  const response = await call("/computer-use", { method: "POST", body: { screenshot: shot.data, pageLabel: step.pageText, mediaType: "image/jpeg" } });
  if (!response.ok) return null;
  const point = await response.json();
  if (!point.found) return null;
  const x = point.x / ratio;
  const y = point.y / ratio;
  await send(target, "Input.dispatchMouseEvent", { type: "mouseMoved", x, y });
  await send(target, "Input.dispatchMouseEvent", { type: "mousePressed", x, y, button: "left", clickCount: 1 });
  await send(target, "Input.dispatchMouseEvent", { type: "mouseReleased", x, y, button: "left", clickCount: 1 });
  const typed = !step.optionTexts?.length && !["choice", "multi-choice", "boolean", "file"].includes(step.kind);
  if (!typed) return "clicked where the model pointed";
  await evaluate(target, () => {
    const element = document.activeElement;
    if (element && typeof element.select === "function") element.select();
  }, null);
  await send(target, "Input.insertText", { text: String(step.value ?? "") });
  return "typed where the model pointed";
}

fill.addEventListener("click", async () => {
  if (!selected) return;
  if (!chrome.debugger) {
    show("On the extensions page, click Reload. The version must say 0.4.0.");
    return;
  }
  const tab = await activeTab();
  if (!tab?.id) {
    show("Open the form page first. This cannot fill edge:// or chrome:// pages.");
    return;
  }
  const record = selected;
  const target = { tabId: tab.id };
  fill.disabled = true;
  show("Reading the page.");
  let attached = false;
  try {
    const planResponse = await call(`/form-instances/${record.id}/fill-plan`);
    if (planResponse.status === 423) {
      const frozen = await planResponse.json().catch(() => ({}));
      show(frozen.message || "This form is being updated. Filling is paused until the new model is published.");
      return;
    }
    if (planResponse.status === 404 || planResponse.status === 409) {
      show(await errorText(planResponse));
      await load();
      return;
    }
    if (!planResponse.ok) {
      show(await errorText(planResponse));
      return;
    }
    const plan = await planResponse.json();
    const steps = plan.steps || [];
    if (steps.length === 0) {
      show("This record has no values to enter.");
      return;
    }
    const lines = [];
    if (plan.frozen && plan.warning) lines.push(plan.warning, "");
    if (plan.address && formKey(plan.address) !== formKey(tab.url))
      lines.push(`The open page is not ${plan.address}. Filling it anyway.`, "");

    try {
      await chrome.debugger.attach(target, "1.3");
      attached = true;
    } catch (error) {
      show(`The extension could not attach to this tab (${error.message}). Close the developer tools on it and try again.`);
      return;
    }

    const labels = [...new Set(steps.filter((step) => !step.shownConditionally && step.pageText).map((step) => step.pageText))];
    const missing = labels.length ? await evaluate(target, pageHas, labels) : [];
    const current = currentStep(steps, missing);
    if (labels.length > 0 && current.share < 0.5) {
      const summary = "The open page does not match the published model. Missing: " + missing.slice(0, 20).join(", ");
      if (!plan.frozen) await reportChange(record.organizationId, plan.formId, summary);
      show(summary + (plan.frozen ? "" : "\n\nThe admin was told that the form changed."));
      return;
    }

    const now = steps.filter((step) => (step.step || 1) === current.number);
    const later = steps.filter((step) => (step.step || 1) !== current.number);
    const outcome = (await evaluate(target, executePlan, now)) || [];
    for (const item of outcome) {
      if (item.status !== "not found") continue;
      const step = now.find((entry) => entry.property === item.name);
      const done = step ? await fillFromScreen(target, step).catch(() => null) : null;
      if (done) item.status = done;
    }
    for (const item of outcome) lines.push(`${item.name}: ${item.status}`);
    const otherSteps = [...new Set(later.map((step) => step.step || 1))].sort((a, b) => a - b);
    if (otherSteps.length > 0)
      lines.push("", `${later.length} value(s) belong to step ${otherSteps.join(", ")} of the form. Move to that step and press Fill again.`);
    show(lines.join("\n"));

    const entered = outcome.filter((item) => !["not found", "hidden", "not accepted by the page"].includes(item.status));
    if (entered.length > 0) {
      await call("/fill-sessions", {
        method: "POST",
        body: { organizationId: record.organizationId, formId: plan.formId, instanceId: record.id, step: current.number }
      }).catch(() => null);
      await call("/filled-forms", {
        method: "POST",
        body: {
          organizationId: record.organizationId,
          summary: `Step ${current.number}: ` + outcome.map((item) => `${item.name}: ${item.status}`).join("; "),
          formAddress: plan.address || record.formAddress || "",
          recordLabel: record.label || record.typeName || "",
          instanceId: record.id
        }
      }).catch(() => null);
    }
    // While the form is already being reinterpreted, another report would only repeat the open one.
    const lost = outcome.filter((item) => item.status === "not found");
    if (!plan.frozen && lost.length > 0) {
      const reported = await reportChange(record.organizationId, plan.formId,
        `The open page does not match the published model. Not found on step ${current.number}: ${lost.map((item) => item.name).join(", ")}`);
      if (reported) show(status.textContent + "\n\nThe admin was told that some fields could not be found.");
    }
  } catch (error) {
    show(error.message || "Could not enter the record.");
  } finally {
    if (attached) {
      try { await chrome.debugger.detach(target); } catch { /* already detached */ }
    }
    fill.disabled = !selected;
  }
});

// Runs in the page. Returns the labels the page does not show.
function pageHas(labels) {
  const text = (value) => (value || "").replace(/\s+/g, " ").trim().toLowerCase();
  const shown = (element) => (element ? element.innerText ?? element.textContent ?? "" : "");
  const pieces = [shown(document.body)];
  for (const frame of document.querySelectorAll("iframe")) {
    try { if (frame.contentDocument?.body) pieces.push(shown(frame.contentDocument.body)); } catch { /* another origin */ }
  }
  const page = text(pieces.join(" "));
  return labels.filter((label) => label && !page.includes(text(label)));
}

// Runs in the page. Enters each value, then reads it back.
function executePlan(steps) {
  const text = (value) => (value || "").replace(/\s+/g, " ").trim();
  const shown = (element) => element.innerText ?? element.textContent ?? "";
  const same = (left, right) => text(left).toLowerCase() === text(right).toLowerCase();
  const seen = (element) => element.getClientRects().length > 0;
  const truthy = (value) => /^(true|yes|on|1|tak|checked)$/i.test(text(String(value)));
  const controls = "input:not([type=hidden]), textarea, select";
  const isControl = (element) => !!element?.matches?.(controls);
  // The control a label belongs to: its for= target, a control inside it, the next sibling, or the only
  // control of a small surrounding box. Never the first control of the whole form.
  const near = (root, label) => {
    if (!label) return null;
    if (label.control) return label.control;
    if (label.htmlFor) {
      const target = root.getElementById(label.htmlFor);
      if (target) return target;
    }
    const inside = label.querySelector?.(controls);
    if (inside) return inside;
    let sibling = label.nextElementSibling;
    for (let index = 0; sibling && index < 3; index++, sibling = sibling.nextElementSibling) {
      if (isControl(sibling)) return sibling;
      const nested = sibling.querySelector?.(controls);
      if (nested) return nested;
      if (sibling.matches?.("label, legend")) break;
    }
    let box = label.parentElement;
    for (let depth = 0; box && depth < 4; depth++, box = box.parentElement) {
      const found = box.querySelectorAll(controls);
      if (found.length === 1) return found[0];
      if (found.length > 1) break;
    }
    return null;
  };
  const labelFor = (root, wanted) => {
    const matches = (selector) => [...root.querySelectorAll(selector)].filter((element) => seen(element) && same(shown(element), wanted));
    return matches("label, legend")[0]
      || matches("span, p, div, dt, th, td").sort((left, right) => shown(left).length - shown(right).length)[0]
      || null;
  };
  // Playwright counts the main frame as 0; window.frames starts at the first child frame.
  const rootFor = (index) => {
    if (!index) return document;
    try {
      const frame = window.frames[index - 1];
      return frame && frame.document ? frame.document : document;
    } catch {
      return document;
    }
  };
  const isoDate = (value) => {
    const match = /^(\d{1,2})[./-](\d{1,2})[./-](\d{4})$/.exec(text(value));
    return match ? `${match[3]}-${match[2].padStart(2, "0")}-${match[1].padStart(2, "0")}` : text(value);
  };
  const outcome = [];
  for (const step of steps) {
    const root = rootFor(step.frame);
    const view = root.defaultView || window;
    let control = null;
    if (step.selector) {
      try { control = root.querySelector(step.selector); } catch { control = null; }
    }
    if (!control && step.pageText) control = near(root, labelFor(root, step.pageText));
    if (step.incompleteList) {
      const match = [...root.querySelectorAll("option, [role=option], li")].find((element) => seen(element) && (same(shown(element), step.value) || text(shown(element)).toLowerCase().includes(text(step.value).toLowerCase())));
      if (match) {
        if (match.tagName === "OPTION" && match.parentElement?.closest("select")) {
          const select = match.parentElement.closest("select");
          select.value = match.value;
          select.dispatchEvent(new view.Event("input", { bubbles: true }));
          select.dispatchEvent(new view.Event("change", { bubbles: true }));
        } else {
          match.click();
        }
        outcome.push({ name: step.property, status: "matched on the page" });
        continue;
      }
    }
    if (!control) {
      outcome.push({ name: step.property, status: step.shownConditionally ? "hidden" : "not found" });
      continue;
    }
    if (control.tagName === "SELECT") {
      const match = [...control.options].find((item) => same(item.text, step.value) || same(item.value, step.value));
      if (!match) {
        outcome.push({ name: step.property, status: "not found" });
        continue;
      }
      control.value = match.value;
      control.dispatchEvent(new view.Event("input", { bubbles: true }));
      control.dispatchEvent(new view.Event("change", { bubbles: true }));
      outcome.push({ name: step.property, status: control.value === match.value ? "chosen" : "not accepted by the page" });
      continue;
    }
    const type = (control.getAttribute("type") || "").toLowerCase();
    if (type === "checkbox") {
      if (control.checked !== truthy(step.value)) control.click();
      outcome.push({ name: step.property, status: control.checked === truthy(step.value) ? "set" : "not accepted by the page" });
      continue;
    }
    if (type === "radio") {
      // The selector names one radio of the group; the value picks the radio, by its value or its label.
      const group = control.name
        ? [...root.querySelectorAll("input[type=radio]")].filter((input) => input.name === control.name)
        : [control];
      const radio = group.find((input) => same(input.value, step.value) || [...(input.labels || [])].some((label) => same(shown(label), step.value)));
      if (radio) {
        if (!radio.checked) radio.click();
        outcome.push({ name: step.property, status: radio.checked ? "chosen" : "not accepted by the page" });
        continue;
      }
    }
    if (type === "radio" || (step.optionTexts && step.optionTexts.some((item) => same(item, step.value)))) {
      const choice = [...root.querySelectorAll("label, [role=radio], [role=option], li, button")].find((element) => seen(element) && same(shown(element), step.value));
      if (!choice) {
        outcome.push({ name: step.property, status: "not found" });
        continue;
      }
      choice.click();
      outcome.push({ name: step.property, status: "clicked" });
      continue;
    }
    const value = type === "date" ? isoDate(step.value) : String(step.value ?? "");
    const prototype = control.tagName === "TEXTAREA" ? view.HTMLTextAreaElement.prototype : view.HTMLInputElement.prototype;
    const setter = Object.getOwnPropertyDescriptor(prototype, "value")?.set;
    control.focus?.();
    if (setter) setter.call(control, value);
    else control.value = value;
    control.dispatchEvent(new view.Event("input", { bubbles: true }));
    control.dispatchEvent(new view.Event("change", { bubbles: true }));
    control.blur?.();
    outcome.push({ name: step.property, status: control.value === value ? "entered" : "not accepted by the page" });
  }
  return outcome;
}

document.getElementById("reload").addEventListener("click", () => load());

document.getElementById("chat").addEventListener("submit", async (event) => {
  event.preventDefault();
  const message = document.getElementById("message");
  const reply = document.getElementById("reply");
  const text = message.value.trim();
  if (!text) return;
  reply.textContent = "Asking.";
  try {
    const response = await call("/chat", { method: "POST", body: { message: text } });
    if (!response.ok) {
      reply.textContent = await errorText(response);
    } else {
      const body = await response.json();
      const sources = (body.sources || []).map((source) => source.page ? `${source.fileName}, page ${source.page}` : source.fileName).filter(Boolean);
      reply.textContent = sources.length ? `${body.reply}\n\n${sources.join("\n")}` : body.reply;
    }
    if (response.ok) message.value = "";
  } catch (error) {
    reply.textContent = error.message;
  }
});

chrome.storage.onChanged.addListener((changes, area) => {
  if ((area === "local" && changes.token) || (area === "sync" && changes.apiBase)) load();
});
chrome.tabs.onActivated.addListener(() => { if (!selected) load(); });
load();

// Records are rebuilt in the background after an upload or a new publication. Reload the list when the
// change feed moves, unless a record is chosen and about to be filled.
let latestChange = null;
async function watchChanges() {
  try {
    const response = await call(`/records-changes?after=${latestChange ?? 0}`);
    if (!response.ok) return;
    const body = await response.json();
    if (latestChange !== null && body.latest > latestChange && !selected) {
      await load();
      show("Records were rebuilt. The list is up to date.");
    }
    latestChange = body.latest;
  } catch {
    // The API is away; the next tick tries again.
  }
}
watchChanges();
setInterval(watchChanges, 20000);
