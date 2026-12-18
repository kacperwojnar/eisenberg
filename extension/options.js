const web = document.getElementById("webOrigin");
const api = document.getElementById("apiBase");
const saved = document.getElementById("saved");

function origins(text) {
  return text
    .split(/[\s,]+/)
    .map((item) => item.trim())
    .filter(Boolean)
    .map((item) => {
      try { return new URL(item).origin; } catch { return ""; }
    })
    .filter(Boolean)
    .join(" ");
}

chrome.storage.sync.get({ apiBase: "", webOrigin: "" }, (stored) => {
  web.value = stored.webOrigin;
  api.value = stored.apiBase;
});

document.getElementById("options").addEventListener("submit", async (event) => {
  event.preventDefault();
  const webOrigin = origins(web.value);
  const apiBase = api.value.trim().replace(/\/+$/, "");
  if (!webOrigin) {
    saved.textContent = "Enter the website address, for example https://eisenberg.example.com.";
    return;
  }
  if (apiBase && !/^https:\/\//i.test(apiBase)) {
    saved.textContent = "The API address must start with https://.";
    return;
  }
  await chrome.storage.sync.set({ webOrigin, apiBase });
  web.value = webOrigin;
  saved.textContent = "Saved.";
});
