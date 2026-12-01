chrome.runtime.onInstalled.addListener((details) => {
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true });
  // The first thing to set is the address of the eisenberg website, so the extension can take its account.
  if (details.reason === "install") chrome.runtime.openOptionsPage();
});
