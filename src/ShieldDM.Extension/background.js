const HOST_NAME = "com.shielddm.native";

let settings = {
  enabled: true,
  capturedExtensions: new Set([
    "3GP", "7Z", "AAC", "AVI", "BIN", "BZ2", "EXE", "FLV", "GZ", "IMG",
    "ISO", "M4A", "M4V", "MKV", "MOV", "MP3", "MP4", "MSI", "PDF", "RAR",
    "TAR", "TORRENT", "WAV", "WMV", "ZIP"
  ]),
  excludedSites: ["localhost", "127.0.0.1", "intranet.local"],
  minAutoCaptureSizeMb: 1
};

let altBypassUntil = 0;
const tabMedia = new Map(); // tabId -> Array<{ url, type, title, ts }>
const recentPasswordHints = []; // Array<{ val, ts }> (15 min TTL)

async function loadTabMedia(tabId) {
  if (tabMedia.has(tabId)) return tabMedia.get(tabId);
  try {
    if (chrome.storage?.session) {
      const key = `tabMedia_${tabId}`;
      const res = await chrome.storage.session.get([key]);
      if (Array.isArray(res[key])) {
        tabMedia.set(tabId, res[key]);
        return res[key];
      }
    }
  } catch {}
  return [];
}

function saveTabMedia(tabId, list) {
  tabMedia.set(tabId, list);
  try {
    if (chrome.storage?.session) {
      chrome.storage.session.set({ [`tabMedia_${tabId}`]: list });
    }
  } catch {}
}

function removeTabMedia(tabId) {
  tabMedia.delete(tabId);
  try {
    if (chrome.storage?.session) {
      chrome.storage.session.remove(`tabMedia_${tabId}`);
    }
  } catch {}
}

function addPasswordHints(hints) {
  const now = Date.now();
  for (const raw of hints || []) {
    const val = String(raw || "").trim();
    if (!val || val.length > 64) continue;
    const idx = recentPasswordHints.findIndex((h) => h.val === val);
    if (idx >= 0) recentPasswordHints.splice(idx, 1);
    recentPasswordHints.unshift({ val, ts: now });
  }
  while (recentPasswordHints.length > 10) recentPasswordHints.pop();
}

function getActivePasswordHints() {
  const cutoff = Date.now() - 15 * 60 * 1000;
  return recentPasswordHints.filter((h) => h.ts >= cutoff).map((h) => h.val);
}

function sendNative(payload) {
  return new Promise((resolve) => {
    try {
      chrome.runtime.sendNativeMessage(HOST_NAME, payload, (resp) => {
        if (chrome.runtime.lastError) {
          resolve({ ok: false, error: chrome.runtime.lastError.message });
          return;
        }
        resolve(resp || { ok: false, error: "Empty response" });
      });
    } catch (err) {
      resolve({ ok: false, error: err?.message || String(err) });
    }
  });
}

async function syncSettings() {
  const stored = await chrome.storage.local.get(["captureEnabled", "cachedNativeSettings"]);
  if (typeof stored.captureEnabled === "boolean") {
    settings.enabled = stored.captureEnabled;
  }
  if (stored.cachedNativeSettings) {
    applyNativeSettings(stored.cachedNativeSettings);
  }

  const resp = await sendNative({ action: "getSettings" });
  if (resp && resp.ok) {
    applyNativeSettings(resp);
    chrome.storage.local.set({ cachedNativeSettings: resp });
  }
}

function applyNativeSettings(resp) {
  if (resp.capturedExtensions) {
    settings.capturedExtensions = new Set(
      resp.capturedExtensions
        .split(/\s+/)
        .map((s) => s.trim().replace(/^\./, "").toUpperCase())
        .filter(Boolean)
    );
  }
  if (resp.excludedSites) {
    settings.excludedSites = resp.excludedSites
      .split(/\r?\n/)
      .map((s) => s.trim().toLowerCase())
      .filter(Boolean);
  }
  if (typeof resp.minAutoCaptureSizeMb === "number") {
    settings.minAutoCaptureSizeMb = resp.minAutoCaptureSizeMb;
  }
}

let settingsReady = syncSettings();

function isExcludedUrl(url) {
  try {
    const host = new URL(url).hostname.toLowerCase();
    return settings.excludedSites.some((site) => host === site || host.endsWith("." + site));
  } catch {
    return true;
  }
}

function getExtension(fileName, url) {
  const target = fileName || url.split("?")[0];
  const m = target.match(/\.([a-zA-Z0-9]{1,6})$/);
  return m ? m[1].toUpperCase() : "";
}

async function buildCookieHeader(url) {
  try {
    const cookies = await chrome.cookies.getAll({ url });
    if (!cookies || cookies.length === 0) return "";
    return cookies.map((c) => `${c.name}=${c.value}`).join("; ");
  } catch {
    return "";
  }
}

async function dispatchToShieldDM({ url, fileName, referrer, category, formatId, sizeBytes, isSubtitle, subLang, showDialog }) {
  if (typeof url !== "string" || !/^(https?:\/\/|magnet:\?)/i.test(url.trim())) {
    return { ok: false, error: "Unsupported URL scheme" };
  }
  const cookies = await buildCookieHeader(url);
  return await sendNative({
    action: "download",
    url,
    fileName: fileName || undefined,
    referrer: referrer || undefined,
    userAgent: navigator.userAgent,
    cookies: cookies || undefined,
    category: category || undefined,
    formatId: formatId || undefined,
    sizeBytes: sizeBytes || 0,
    isSubtitle: Boolean(isSubtitle),
    subLang: subLang || undefined,
    showDialog: Boolean(showDialog),
    passwordHints: getActivePasswordHints()
  });
}

const interceptedDownloadIds = new Set();

function isKnownDirectDownloadUrl(url) {
  try {
    const u = new URL(url);
    return /\/_layouts\/15\/download\.aspx$/i.test(u.pathname);
  } catch {
    return false;
  }
}

function isFreshActiveDownload(item) {
  if (!item || item.state !== "in_progress" || item.paused) return false;
  if (item.startTime) {
    const startMs = Date.parse(item.startTime);
    if (Number.isFinite(startMs) && Date.now() - startMs > 60000) {
      return false;
    }
  }
  return true;
}

function shouldInterceptDownload(item) {
  if (!settings.enabled || Date.now() < altBypassUntil) return null;
  if (!isFreshActiveDownload(item)) return null;

  const url = item.finalUrl || item.url;
  if (!url || url.startsWith("blob:") || url.startsWith("data:") || isExcludedUrl(url)) return null;

  const ext = getExtension(item.filename, url);
  const sizeBytes = item.totalBytes > 0 ? item.totalBytes : item.fileSize;
  const minBytes = settings.minAutoCaptureSizeMb * 1024 * 1024;
  const isTorrent = ext === "TORRENT" || item.mime === "application/x-bittorrent";
  const matchesExt = isTorrent || isKnownDirectDownloadUrl(url) || (ext && settings.capturedExtensions.has(ext));
  const meetsSize = isTorrent || sizeBytes <= 0 || sizeBytes >= minBytes;
  if (!matchesExt || !meetsSize) return null;

  return url;
}

// 1. Intercept browser downloads (Chromium onCreated + onDeterminingFilename, Firefox fallback)
if (chrome.downloads.onCreated) {
  chrome.downloads.onCreated.addListener(async (item) => {
    await settingsReady;
    const url = shouldInterceptDownload(item);
    if (!url) return;

    interceptedDownloadIds.add(item.id);
    chrome.downloads.pause(item.id, () => { void chrome.runtime.lastError; });
    const res = await dispatchToShieldDM({ url, fileName: item.filename || undefined, referrer: item.referrer });
    if (res && res.ok) {
      chrome.downloads.cancel(item.id, () => {
        void chrome.runtime.lastError;
        chrome.downloads.erase({ id: item.id }, () => { void chrome.runtime.lastError; });
      });
    } else {
      interceptedDownloadIds.delete(item.id);
      chrome.downloads.resume(item.id, () => { void chrome.runtime.lastError; });
    }
  });
}

if (chrome.downloads.onDeterminingFilename) {
  chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
    if (interceptedDownloadIds.has(item.id)) {
      return true;
    }
    const url = shouldInterceptDownload(item);
    if (!url) {
      suggest();
      return;
    }

    (async () => {
      try {
        await settingsReady;
        const confirmedUrl = shouldInterceptDownload(item);
        if (!confirmedUrl) {
          suggest();
          return;
        }
        const res = await dispatchToShieldDM({
          url: confirmedUrl,
          fileName: item.filename,
          referrer: item.referrer
        });

        if (res && res.ok) {
          chrome.downloads.cancel(item.id, () => {
            void chrome.runtime.lastError;
            chrome.downloads.erase({ id: item.id }, () => { void chrome.runtime.lastError; });
          });
        } else {
          suggest();
        }
      } catch {
        suggest();
      }
    })();

    return true;
  });
}

// 2. Media Sniffer (webRequest)
chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    if (details.tabId < 0) return;
    const url = details.url;
    if (!url || url.startsWith("blob:") || url.startsWith("data:")) return;

    // Filter out tiny media segments (.ts / .m4s)
    const lower = url.toLowerCase().split("?")[0];
    if (lower.endsWith(".ts") || lower.endsWith(".m4s")) return;

    const ctHeader = (details.responseHeaders || []).find(
      (h) => h.name.toLowerCase() === "content-type"
    );
    const ct = (ctHeader?.value || "").toLowerCase();

    const isStreamManifest = lower.endsWith(".m3u8") || lower.endsWith(".mpd") || ct.includes("mpegurl") || ct.includes("dash+xml");
    const isVideo = ct.startsWith("video/") || lower.endsWith(".mp4") || lower.endsWith(".webm") || lower.endsWith(".mkv");

    if (!isStreamManifest && !isVideo) return;

    loadTabMedia(details.tabId).then((list) => {
      if (!list.some((x) => x.url === url)) {
        list.unshift({
          url,
          type: isStreamManifest ? (lower.endsWith(".mpd") ? "DASH" : "HLS") : "VIDEO",
          initiator: details.initiator || "",
          ts: Date.now()
        });
        if (list.length > 25) list.pop();
        saveTabMedia(details.tabId, list);
        chrome.action.setBadgeText({ tabId: details.tabId, text: String(list.length) });
        chrome.action.setBadgeBackgroundColor({ tabId: details.tabId, color: "#1565C0" });
      }
    });
  },
  { urls: ["<all_urls>"] },
  ["responseHeaders"]
);

chrome.tabs.onRemoved.addListener((tabId) => removeTabMedia(tabId));

// 3. Context Menu
chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create(
      {
        id: "shielddm-download-link",
        title: "Download with ShieldDM",
        contexts: ["link", "video", "audio"]
      },
      () => { void chrome.runtime.lastError; }
    );
  });
  settingsReady = syncSettings();
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId !== "shielddm-download-link") return;
  const targetUrl = info.linkUrl || info.srcUrl;
  if (!targetUrl) return;

  await dispatchToShieldDM({
    url: targetUrl,
    referrer: tab?.url || info.pageUrl
  });
});

// 4. Messages from content.js & popup.js
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg?.type === "record_password_hint" && Array.isArray(msg.hints)) {
    addPasswordHints(msg.hints);
    sendResponse({ ok: true });
    return;
  }

  if (msg?.type === "alt_bypass") {
    altBypassUntil = Date.now() + 2500;
    sendResponse({ ok: true });
    return;
  }

  if (msg?.type === "mse_detected" && sender.tab?.id >= 0) {
    const tabId = sender.tab.id;
    const entryUrl = sender.tab.url || msg.pageUrl;
    loadTabMedia(tabId).then((list) => {
      if (entryUrl && !list.some((x) => x.url === entryUrl && x.type === "MSE")) {
        list.unshift({
          url: entryUrl,
          type: "MSE",
          mimeType: msg.mimeType || "video/mp4",
          ts: Date.now()
        });
        if (list.length > 25) list.pop();
        saveTabMedia(tabId, list);
        chrome.action.setBadgeText({ tabId, text: String(list.length) });
      }
      sendResponse({ ok: true });
    });
    return true;
  }

  if (msg?.type === "check_page_support") {
    (async () => {
      const res = await sendNative({ action: "checkPageSupport", url: msg.url });
      sendResponse(res);
    })();
    return true;
  }

  if (msg?.type === "get_tab_media") {
    (async () => {
      await settingsReady;
      const [ping, media, pageSupport] = await Promise.all([
        sendNative({ action: "ping" }),
        loadTabMedia(msg.tabId),
        msg.url ? sendNative({ action: "checkPageSupport", url: msg.url }) : Promise.resolve({ supported: false })
      ]);
      sendResponse({
        ok: true,
        nativeOk: Boolean(ping?.ok),
        appRunning: Boolean(ping?.appRunning),
        captureEnabled: settings.enabled,
        pageSupported: Boolean(pageSupport?.supported),
        media
      });
    })();
    return true;
  }

  if (msg?.type === "toggle_capture") {
    settings.enabled = Boolean(msg.enabled);
    chrome.storage.local.set({ captureEnabled: settings.enabled });
    sendResponse({ ok: true, enabled: settings.enabled });
    return;
  }

  if (msg?.type === "get_video_formats") {
    (async () => {
      const res = await sendNative({ action: "getFormats", url: msg.url });
      sendResponse(res);
    })();
    return true;
  }

  if (msg?.type === "send_download") {
    (async () => {
      const res = await dispatchToShieldDM({
        url: msg.url,
        fileName: msg.fileName,
        referrer: msg.referrer,
        category: msg.category,
        formatId: msg.formatId,
        sizeBytes: msg.sizeBytes,
        isSubtitle: msg.isSubtitle,
        subLang: msg.subLang,
        showDialog: msg.showDialog
      });
      sendResponse(res);
    })();
    return true;
  }
});
