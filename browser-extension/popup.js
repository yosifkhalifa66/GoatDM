const sendButton = document.getElementById("send");
const status = document.getElementById("status");
let handoffUrl = null;

chrome.tabs.query({ active: true, lastFocusedWindow: true }, tabs => {
  const pageUrl = tabs[0]?.url;
  if (!pageUrl || !["http:", "https:"].includes(new URL(pageUrl).protocol)) {
    sendButton.textContent = "This page cannot be sent";
    status.textContent = "Choose a regular web page.";
    return;
  }

  handoffUrl = `goatdm://add?url=${encodeURIComponent(pageUrl)}`;
  sendButton.disabled = false;
  sendButton.textContent = "Send page to GoatDM";
});

sendButton.addEventListener("click", () => {
  if (!handoffUrl)
    return;
  window.location.href = handoffUrl;
  status.textContent = "Opening GoatDM…";
  sendButton.disabled = true;
});
