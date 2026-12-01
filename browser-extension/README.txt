GoatDM browser handoff (Chrome and Edge)

The extension does not watch pages or intercept downloads. It reads the current
tab URL only after you open the extension popup, then sends it only after you
press "Send page to GoatDM". For an individual link, right-click it and choose
"Download link with GoatDM".

To install manually:
1. Install GoatDM using GoatDM-Setup.exe and enable the optional browser handoff,
   or register the goatdm: link handler through the installer again.
2. Open chrome://extensions or edge://extensions.
3. Turn on Developer mode and choose "Load unpacked".
4. Select this browser-extension folder.

The extension requests activeTab for the popup and contextMenus for the explicit
right-click action. It does not collect browsing history, run content scripts,
or attempt to bypass site restrictions.
