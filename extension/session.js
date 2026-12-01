// Copies the website's account into the extension, so the extension signs in as the same person.
// It runs on every page, but it only reads a page whose origin is the eisenberg website set in the
// options. Any other site could pretend to be the website and point the extension at its own server.
(async () => {
  if (document.documentElement.dataset.eisenberg !== "web") return;
  const { webOrigin } = await chrome.storage.sync.get({ webOrigin: "http://localhost:3000" });
  const allowed = String(webOrigin || "")
    .split(/[\s,]+/)
    .map((origin) => origin.trim().replace(/\/+$/, ""))
    .filter(Boolean);
  if (!allowed.includes(location.origin)) return;

  const api = document.querySelector('meta[name="eisenberg-api"]')?.content || "";
  await chrome.storage.local.set({
    token: sessionStorage.getItem("eisenberg-token") || "",
    devUser: localStorage.getItem("eisenberg-dev-user") === "admin" ? "admin" : "user"
  });
  if (/^https?:\/\//i.test(api)) await chrome.storage.sync.set({ apiBase: api.replace(/\/+$/, "") });
})();
