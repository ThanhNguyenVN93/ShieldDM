document.addEventListener("DOMContentLoaded", async () => {
  const hostStatus = document.getElementById("hostStatus");
  const captureToggle = document.getElementById("captureToggle");
  const mediaList = document.getElementById("mediaList");

  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab) return;

  chrome.runtime.sendMessage({ type: "get_tab_media", tabId: tab.id }, (resp) => {
    if (chrome.runtime.lastError || !resp || !resp.ok) {
      hostStatus.textContent = "Disconnected";
      hostStatus.className = "status warn";
      return;
    }

    captureToggle.checked = resp.captureEnabled;

    if (resp.nativeOk) {
      hostStatus.textContent = resp.appRunning ? "Connected (App Ready)" : "Native Host Ready";
      hostStatus.className = "status ok";
    } else {
      hostStatus.textContent = "Native Host Not Registered";
      hostStatus.className = "status warn";
    }

    const items = [...(resp.media || [])];
    const isVideoPage = /^https?:\/\/([^/]+\.)?(youtube\.com\/watch|youtu\.be\/|tiktok\.com\/(?:@[^/]+\/(?:video|photo)\/\d+|t\/[A-Za-z0-9]+)|(?:vm|vt)\.tiktok\.com\/|vimeo\.com\/|twitch\.tv\/|bilibili\.com\/|facebook\.com\/(?:watch|reel|reels|share\/[vr]|.*\/videos)|fb\.watch)/i.test(tab.url || "");
    if (isVideoPage && !items.some((x) => x.url === tab.url)) {
      items.unshift({
        url: tab.url,
        type: "YT-DLP",
        label: tab.title || tab.url
      });
    }
    if (items.length === 0) return;

    mediaList.innerHTML = "";
    for (const item of items) {
      const row = document.createElement("div");
      row.className = "media-item";

      const meta = document.createElement("div");
      meta.className = "media-meta";

      const badge = document.createElement("span");
      badge.className = "badge";
      badge.textContent = item.type || "MEDIA";

      const urlEl = document.createElement("div");
      urlEl.className = "url";
      urlEl.title = item.url;
      urlEl.textContent = item.label || item.url;

      meta.appendChild(badge);
      meta.appendChild(urlEl);

      const btn = document.createElement("button");
      btn.className = "dl-btn";
      btn.textContent = "Download";
      btn.addEventListener("click", () => {
        btn.disabled = true;
        btn.textContent = "Sending...";
        chrome.runtime.sendMessage(
          {
            type: "send_download",
            url: item.url,
            fileName: item.type === "YT-DLP" && item.label
              ? item.label.replace(/\s*(?:-\s*YouTube|\|\s*Facebook)$/i, "").trim() + ".mp4"
              : undefined,
            referrer: tab.url,
            category: "Video"
          },
          (res) => {
            if (chrome.runtime.lastError || !res?.ok) {
              btn.disabled = false;
              btn.textContent = "Retry";
              return;
            }
            btn.textContent = "Queued ✓";
          }
        );
      });

      row.appendChild(meta);
      row.appendChild(btn);
      mediaList.appendChild(row);
    }
  });

  captureToggle.addEventListener("change", () => {
    chrome.runtime.sendMessage({
      type: "toggle_capture",
      enabled: captureToggle.checked
    });
  });
});
