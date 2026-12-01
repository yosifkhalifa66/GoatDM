const menuId = "goatdm-download-link";

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: menuId,
      title: "Download link with GoatDM",
      contexts: ["link"]
    });
  });
});

chrome.contextMenus.onClicked.addListener((info) => {
  if (info.menuItemId !== menuId || !info.linkUrl)
    return;

  let link;
  try {
    link = new URL(info.linkUrl);
  } catch {
    return;
  }
  if (!["http:", "https:"].includes(link.protocol))
    return;

  const handoffUrl = `goatdm://add?url=${encodeURIComponent(link.href)}`;
  chrome.tabs.create({ url: handoffUrl, active: false });
});
