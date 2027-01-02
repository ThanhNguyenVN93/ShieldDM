# Privacy Policy — ShieldDM Browser Integration

**Last updated:** January 2, 2027

ShieldDM Browser Integration ("the Extension") is a companion browser extension for the open-source **ShieldDM** desktop download manager on Windows (`https://github.com/ThanhNguyenVN93/ShieldDM`).

## 1. Data Accessed by the Extension

To hand off downloads and media streams to your local ShieldDM desktop application, the Extension may temporarily access:

- **Download URLs and filenames** (`downloads` permission) when you start or trigger a download.
- **Website cookies** (`cookies` permission) strictly for the specific URL being sent to ShieldDM, so authenticated downloads can be resumed or completed by the desktop client.
- **Network response headers and media stream URLs** (`webRequest` and `<all_urls>` host permissions) to detect downloadable video/audio streams (such as HLS/DASH manifests) on the active tab.
- **Optional archive password hints** from download pages (excluding pages with password input fields and financial/banking domains) to assist ShieldDM's local auto-unpack feature.
- **Extension preferences** (`storage` permission), such as whether download capture is enabled.

## 2. How Data Is Used and Shared

- **100% Local Processing:** All accessed URLs, cookies, headers, and hints are transmitted **only locally** on your machine via Browser Native Messaging (`com.shielddm.native`) to `ShieldDM.NativeHost.exe` and the ShieldDM desktop app.
- **No Remote Servers:** The Extension does **not** transmit, log, sell, or share any user data, browsing history, or cookies to any developer server or third party.
- **No Analytics or Tracking:** The Extension contains no telemetry, advertising SDKs, or third-party tracking scripts.

## 3. Data Retention

- Detected tab media lists are stored temporarily in browser session memory and cleared when the tab is closed.
- Capture toggle and synced desktop settings are stored locally in `chrome.storage.local`.

## 4. Contact

If you have questions about this Privacy Policy, please open an issue at:  
https://github.com/ThanhNguyenVN93/ShieldDM/issues
