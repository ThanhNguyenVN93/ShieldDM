(() => {
  if (window.__shielddmContentInit) return;
  window.__shielddmContentInit = true;

  // Alt + Click bypasses ShieldDM capture for that download
  document.addEventListener(
    "click",
    (e) => {
      if (e.altKey) {
        chrome.runtime.sendMessage({ type: "alt_bypass" });
      }
    },
    true
  );

  // Track SPA page URLs already queried against NativeHost
  let lastCheckedPageUrl = "";
  let lastCheckedPageSupported = false;

  function findActiveVideoElement() {
    const videos = Array.from(document.querySelectorAll("video"));
    if (videos.length === 0) return null;
    let best = null;
    let bestScore = -1;
    const vw = window.innerWidth || document.documentElement.clientWidth || 1;
    const vh = window.innerHeight || document.documentElement.clientHeight || 1;

    for (const v of videos) {
      const rect = v.getBoundingClientRect();
      const ix = Math.max(0, Math.min(rect.right, vw) - Math.max(rect.left, 0));
      const iy = Math.max(0, Math.min(rect.bottom, vh) - Math.max(rect.top, 0));
      const visibleArea = ix * iy;
      const isPlaying = !v.paused && !v.ended && v.readyState > 0;
      const score = (isPlaying ? 1e9 : 0) + visibleArea;
      if (score > bestScore) {
        bestScore = score;
        best = v;
      }
    }
    return best || videos[0];
  }

  function findTikTokPermalink(videoEl) {
    if (!videoEl) return null;
    const containerSelectors = [
      "article",
      '[data-e2e="recommend-list-item-container"]',
      '[data-e2e="user-post-item"]',
      '[class*="DivItemContainer"]',
      '[class*="DivVideoWrapper"]'
    ];
    let scope = videoEl.closest(containerSelectors.join(","));
    if (!scope) {
      let cur = videoEl.parentElement;
      for (let i = 0; i < 12 && cur && cur !== document.body; i++) {
        if (
          cur.querySelector('a[href*="/video/"], a[href*="/photo/"], a[href^="/@"], [id^="xgwrapper-"]') ||
          cur.getAttribute("data-e2e") === "feed-video"
        ) {
          scope = cur;
          break;
        }
        cur = cur.parentElement;
      }
    }
    const searchRoot = scope || videoEl.parentElement || document;

    const links = searchRoot.querySelectorAll('a[href*="/video/"], a[href*="/photo/"]');
    for (const a of links) {
      const href = a.getAttribute("href");
      if (href && /\/@[^/]+\/(?:video|photo)\/\d+/i.test(href)) {
        try {
          return new URL(href, location.origin).href;
        } catch {}
      }
    }

    // TikTok web player (xgplayer) encodes the 19-digit video ID in xgwrapper-*-<id> or element IDs
    let videoId = null;
    const idCandidates = [
      videoEl.id,
      videoEl.closest('[id^="xgwrapper-"]')?.id,
      searchRoot.querySelector('[id^="xgwrapper-"]')?.id,
      videoEl.getAttribute("data-video-id"),
      videoEl.getAttribute("data-item-id"),
      searchRoot.getAttribute?.("data-video-id"),
      searchRoot.getAttribute?.("data-item-id"),
      searchRoot.querySelector("[data-video-id]")?.getAttribute("data-video-id"),
      searchRoot.querySelector("[data-item-id]")?.getAttribute("data-item-id")
    ];
    for (const cand of idCandidates) {
      if (!cand) continue;
      const m = String(cand).match(/(\d{17,21})(?!.*\d)/);
      if (m) {
        videoId = m[1];
        break;
      }
    }

    if (videoId) {
      let handle = "@_";
      const authorLink = searchRoot.querySelector('a[href^="/@"]');
      const href = authorLink?.getAttribute("href") || "";
      const hm = href.match(/^\/(@[^/?#]+)/);
      if (hm) {
        handle = hm[1];
      } else {
        const uid = searchRoot.querySelector('[data-e2e="video-author-uniqueid"]')?.textContent?.trim();
        if (uid) handle = uid.startsWith("@") ? uid : `@${uid}`;
      }
      return `${location.origin}/${handle}/video/${videoId}`;
    }

    return null;
  }

  function findFeedPostPermalink(videoEl) {
    if (!videoEl) return null;
    const scope = videoEl.closest("article, [role='article'], shreddit-post, [data-testid='tweet']");
    if (scope) {
      const postPatterns = [
        /\/[^/]+\/status\/\d+/i,
        /\/(?:p|reel|reels|tv)\/[A-Za-z0-9_-]+/i,
        /\/@[^/]+\/post\/[A-Za-z0-9_-]+/i,
        /\/r\/[^/]+\/comments\/[A-Za-z0-9]+/i,
        /\/(?:watch|reel|videos)\b/i
      ];
      const links = scope.querySelectorAll("a[href]");
      for (const a of links) {
        const href = a.getAttribute("href");
        if (!href) continue;
        if (postPatterns.some((rx) => rx.test(href))) {
          try {
            return new URL(href, location.origin).href;
          } catch {}
        }
      }
    }
    return null;
  }

  function resolveActiveVideoUrl(fallbackTargetUrl) {
    if (lastCheckedPageUrl === location.href && lastCheckedPageSupported) {
      return location.href;
    }

    const activeVid = findActiveVideoElement();
    const feedPermalink = findFeedPostPermalink(activeVid);
    if (feedPermalink) return feedPermalink;

    if (/(?:^|\.)tiktok\.com$/i.test(location.hostname)) {
      const permalink = findTikTokPermalink(activeVid);
      if (permalink) return permalink;
    }

    const videoSrc = activeVid?.currentSrc || activeVid?.src;
    if (videoSrc && !videoSrc.startsWith("blob:")) {
      return videoSrc;
    }
    if (fallbackTargetUrl && fallbackTargetUrl !== location.href) {
      return fallbackTargetUrl;
    }
    return location.href;
  }

  let floatingBtnInjected = false;

  function injectFloatingButton(targetUrl) {
    if (floatingBtnInjected || window.top !== window.self) return;
    if (!document.body) return;
    floatingBtnInjected = true;

    const host = document.createElement("div");
    host.style.position = "fixed";
    host.style.top = "64px";
    host.style.right = "20px";
    host.style.zIndex = "2147483647";
    host.style.pointerEvents = "auto";

    const shadow = host.attachShadow({ mode: "closed" });
    const wrap = document.createElement("div");
    wrap.style.cssText = "position: relative; display: flex; flex-direction: column; align-items: flex-end; font-family: Segoe UI, sans-serif;";

    const btnRow = document.createElement("div");
    btnRow.style.cssText = "display: flex; align-items: center; gap: 6px;";

    const btn = document.createElement("button");
    btn.textContent = "🛡 Download Video (ShieldDM) ▾";
    btn.style.cssText = [
      "background: #1565C0",
      "color: #fff",
      "border: 1px solid #0D47A1",
      "border-radius: 6px",
      "padding: 7px 12px",
      "font-family: Segoe UI, sans-serif",
      "font-size: 12px",
      "font-weight: 600",
      "cursor: pointer",
      "pointer-events: auto",
      "user-select: none",
      "box-shadow: 0 3px 10px rgba(0,0,0,0.28)"
    ].join(";");

    const recBtn = document.createElement("button");
    recBtn.textContent = "⏺ Record";
    recBtn.title = "Record non-DRM stream directly via MediaRecorder (.webm)";
    recBtn.style.cssText = [
      "background: #b91c1c",
      "color: #fff",
      "border: 1px solid #7f1d1d",
      "border-radius: 6px",
      "padding: 7px 10px",
      "font-family: Segoe UI, sans-serif",
      "font-size: 12px",
      "font-weight: 600",
      "cursor: pointer",
      "pointer-events: auto",
      "user-select: none",
      "box-shadow: 0 3px 10px rgba(0,0,0,0.28)"
    ].join(";");

    const menu = document.createElement("div");
    menu.style.cssText = [
      "display: none",
      "margin-top: 4px",
      "min-width: 320px",
      "max-width: 420px",
      "background: #1e1e22",
      "color: #f3f4f6",
      "border: 1px solid #3f3f46",
      "border-radius: 6px",
      "box-shadow: 0 8px 24px rgba(0,0,0,0.45)",
      "padding: 4px 0",
      "font-size: 12px",
      "pointer-events: auto"
    ].join(";");

    let dragging = false;
    let startX = 0, startY = 0, origRight = 20, origTop = 64;
    let cachedUrl = "";
    let cachedFormats = null;

    btn.addEventListener("mousedown", (e) => {
      if (e.button !== 0) return;
      dragging = false;
      startX = e.clientX;
      startY = e.clientY;
      origRight = parseInt(host.style.right || "20", 10);
      origTop = parseInt(host.style.top || "64", 10);

      const onMove = (ev) => {
        const dx = ev.clientX - startX;
        const dy = ev.clientY - startY;
        if (Math.abs(dx) > 12 || Math.abs(dy) > 12) dragging = true;
        if (dragging) {
          host.style.right = Math.max(4, origRight - dx) + "px";
          host.style.top = Math.max(4, origTop + dy) + "px";
        }
      };
      const onUp = () => {
        window.removeEventListener("mousemove", onMove);
        window.removeEventListener("mouseup", onUp);
        if (dragging) {
          setTimeout(() => { dragging = false; }, 50);
        }
      };
      window.addEventListener("mousemove", onMove);
      window.addEventListener("mouseup", onUp);
    });

    function triggerDownload(opt) {
      menu.style.display = "none";
      btn.textContent = "⏳ Sending...";
      const sendUrl = resolveActiveVideoUrl(targetUrl);
      const baseTitle = (cachedFormats?.title || document.title || "video").trim();
      const ext = opt?.ext || "mp4";

      try {
        chrome.runtime.sendMessage(
          {
            type: "send_download",
            url: sendUrl,
            fileName: `${baseTitle}.${ext}`,
            referrer: location.href,
            category: opt?.isSubtitle ? "Documents" : opt?.ext === "mp3" ? "Music" : "Video",
            formatId: opt?.id || undefined,
            sizeBytes: opt?.sizeBytes || 0,
            isSubtitle: Boolean(opt?.isSubtitle),
            subLang: opt?.subLang || undefined
          },
          (res) => {
            if (chrome.runtime.lastError) {
              btn.dataset.needRefresh = "1";
              btn.textContent = "↻ Click to Reload Tab";
              return;
            }
            btn.textContent = res?.ok ? "✓ Sent to ShieldDM" : "⚠ Open ShieldDM";
            setTimeout(() => {
              btn.textContent = "🛡 Download Video (ShieldDM) ▾";
            }, 2000);
          }
        );
      } catch {
        btn.dataset.needRefresh = "1";
        btn.textContent = "↻ Click to Reload Tab";
      }
    }

    function renderMenu(title, items) {
      menu.innerHTML = "";
      const addRow = (leftText, rightText, opt, bold = false) => {
        const row = document.createElement("div");
        row.style.cssText = `display:flex; justify-content:space-between; gap:12px; padding:7px 12px; cursor:pointer; ${bold ? "font-weight:600; border-bottom:1px solid #3f3f46;" : ""}`;
        row.addEventListener("mouseenter", () => { row.style.background = "#27272a"; });
        row.addEventListener("mouseleave", () => { row.style.background = "transparent"; });
        row.addEventListener("click", (ev) => {
          ev.stopPropagation();
          triggerDownload(opt);
        });

        const l = document.createElement("span");
        l.textContent = leftText;
        l.style.cssText = "white-space:nowrap; overflow:hidden; text-overflow:ellipsis;";
        const r = document.createElement("span");
        r.textContent = rightText || "";
        r.style.cssText = "color:#93c5fd; white-space:nowrap; font-size:11px;";

        row.appendChild(l);
        row.appendChild(r);
        menu.appendChild(row);
      };

      addRow("⚡ Best Quality (Auto)", "MP4", null, true);

      if (items && items.length > 0) {
        items.forEach((it, idx) => {
          addRow(`${idx + 1}. ${it.label}`, it.sizeDisplay || "", it, false);
        });
      } else {
        const info = document.createElement("div");
        info.textContent = title || "No extra qualities found";
        info.style.cssText = "padding:8px 12px; color:#9ca3af; font-size:11px;";
        menu.appendChild(info);
      }
    }

    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      if (dragging) return;

      if (btn.dataset.needRefresh === "1") {
        location.reload();
        return;
      }

      if (menu.style.display === "block") {
        menu.style.display = "none";
        return;
      }

      menu.style.display = "block";
      const targetVideoUrl = resolveActiveVideoUrl(targetUrl);
      if (/(?:^|\.)tiktok\.com$/i.test(location.hostname) && !lastCheckedPageSupported && targetVideoUrl === location.href) {
        renderMenu("Open video page (/@user/video/...) or use ⏺ Record", []);
        return;
      }
      if (cachedUrl === targetVideoUrl && cachedFormats) {
        renderMenu(cachedFormats.title, cachedFormats.items);
        return;
      }

      menu.innerHTML = '<div style="padding:10px 12px; color:#93c5fd;">⏳ Fetching qualities &amp; sizes...</div>';
      try {
        chrome.runtime.sendMessage(
          { type: "get_video_formats", url: targetVideoUrl },
          (res) => {
            if (chrome.runtime.lastError) {
              menu.style.display = "none";
              btn.dataset.needRefresh = "1";
              btn.textContent = "↻ Click to Reload Tab";
              return;
            }
            if (res && res.ok) {
              cachedUrl = targetVideoUrl;
              cachedFormats = res;
              renderMenu(res.title, res.items);
            } else {
              renderMenu(res?.error || "Could not inspect formats", []);
            }
          }
        );
      } catch {
        menu.style.display = "none";
        btn.dataset.needRefresh = "1";
        btn.textContent = "↻ Click to Reload Tab";
      }
    }, true);

    document.addEventListener("click", () => {
      menu.style.display = "none";
    });

    let activeRecorder = null;
    let recChunks = [];
    let recTimer = null;
    let recSeconds = 0;

    recBtn.addEventListener("click", (e) => {
      e.stopPropagation();
      if (activeRecorder && activeRecorder.state === "recording") {
        activeRecorder.stop();
        return;
      }

      const vid = document.querySelector("video");
      if (!vid) {
        recBtn.textContent = "⚠ No video";
        setTimeout(() => { recBtn.textContent = "⏺ Record"; }, 2000);
        return;
      }

      if (vid.mediaKeys) {
        recBtn.textContent = "🔒 DRM Blocked";
        setTimeout(() => { recBtn.textContent = "⏺ Record"; }, 2500);
        return;
      }

      const captureFn = vid.captureStream || vid.mozCaptureStream;
      if (typeof captureFn !== "function") {
        recBtn.textContent = "⚠ Unsupported";
        setTimeout(() => { recBtn.textContent = "⏺ Record"; }, 2000);
        return;
      }

      try {
        const stream = captureFn.call(vid);
        const mimeTypes = [
          "video/webm;codecs=vp9,opus",
          "video/webm;codecs=vp8,opus",
          "video/webm"
        ];
        const mimeType = mimeTypes.find((m) => MediaRecorder.isTypeSupported(m)) || "";
        recChunks = [];
        const recorder = mimeType ? new MediaRecorder(stream, { mimeType }) : new MediaRecorder(stream);

        recorder.ondataavailable = (ev) => {
          if (ev.data && ev.data.size > 0) recChunks.push(ev.data);
        };

        recorder.onstop = () => {
          clearInterval(recTimer);
          recTimer = null;
          activeRecorder = null;
          recBtn.textContent = "⏺ Record";
          recBtn.style.background = "#b91c1c";

          if (recChunks.length === 0) return;
          const blob = new Blob(recChunks, { type: mimeType || "video/webm" });
          const blobUrl = URL.createObjectURL(blob);
          const cleanTitle = (document.title || "recorded_video")
            .replace(/[<>:"/\\|?*]+/g, "_")
            .trim();

          const a = document.createElement("a");
          a.href = blobUrl;
          a.download = `${cleanTitle || "recorded_video"}.webm`;
          document.body.appendChild(a);
          a.click();
          a.remove();
          setTimeout(() => URL.revokeObjectURL(blobUrl), 10000);
        };

        activeRecorder = recorder;
        recSeconds = 0;
        recorder.start(1000);
        recBtn.style.background = "#7f1d1d";
        recBtn.textContent = "⏹ Stop (00:00)";
        recTimer = setInterval(() => {
          recSeconds++;
          const mm = String(Math.floor(recSeconds / 60)).padStart(2, "0");
          const ss = String(recSeconds % 60).padStart(2, "0");
          recBtn.textContent = `⏹ Stop (${mm}:${ss})`;
        }, 1000);
      } catch {
        recBtn.textContent = "⚠ CORS/Stream Blocked";
        setTimeout(() => { recBtn.textContent = "⏺ Record"; }, 2500);
      }
    }, true);

    btnRow.appendChild(btn);
    btnRow.appendChild(recBtn);
    wrap.appendChild(btnRow);
    wrap.appendChild(menu);
    shadow.appendChild(wrap);
    document.body.appendChild(host);
  }

  window.addEventListener("message", (event) => {
    if (event.source !== window) return;
    if (event.data?.source === "shielddm-mse") {
      const safePageUrl = location.href;
      chrome.runtime.sendMessage({
        type: "mse_detected",
        mimeType: typeof event.data.mimeType === "string" ? event.data.mimeType.slice(0, 128) : "",
        pageUrl: safePageUrl
      });
      injectFloatingButton(safePageUrl);
    }
  });

  // Detect <video> elements and supported media pages via NativeHost
  const checkVideoElement = () => {
    if (floatingBtnInjected) return;
    const videos = document.querySelectorAll("video");
    for (const vid of videos) {
      if (vid.currentSrc || vid.src || vid.readyState > 0) {
        injectFloatingButton(location.href);
        return;
      }
    }

    const currentUrl = location.href;
    if (currentUrl === lastCheckedPageUrl) {
      if (lastCheckedPageSupported) {
        injectFloatingButton(currentUrl);
      }
      return;
    }

    lastCheckedPageUrl = currentUrl;
    lastCheckedPageSupported = false;
    try {
      chrome.runtime.sendMessage({ type: "check_page_support", url: currentUrl }, (res) => {
        if (chrome.runtime.lastError) return;
        if (res?.supported && location.href === currentUrl && !floatingBtnInjected) {
          lastCheckedPageSupported = true;
          injectFloatingButton(currentUrl);
        }
      });
    } catch {}
  };
  setTimeout(checkVideoElement, 1200);
  document.addEventListener("loadedmetadata", checkVideoElement, true);
  document.addEventListener("play", checkVideoElement, true);
  const obs = new MutationObserver(() => checkVideoElement());
  if (document.body) {
    obs.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ["src"] });
  }

  // Collect archive password hints from download pages (skip login/banking/sensitive pages)
  setTimeout(() => {
    try {
      const host = location.hostname.replace(/^www\./i, "").toLowerCase();
      if (!host) return;
      if (document.querySelector('input[type="password"]')) return;
      if (/(?:^|\.)(?:bank|paypal|stripe|accounts?\.google|login\.microsoftonline|mail\.google|outlook|icloud|1password|bitwarden|lastpass|dashlane)\b/i.test(host)) {
        return;
      }

      const hints = [host];
      const bodyText = document.body?.innerText || "";
      const matches = bodyText.matchAll(/(?:password|pass|mật khẩu|pw)\s*[:\-]\s*([^\s\r\n<>"']{2,40})/gi);
      for (const m of matches) {
        if (m[1] && !hints.includes(m[1])) {
          hints.push(m[1]);
          if (hints.length >= 4) break;
        }
      }
      if (hints.length > 0) {
        chrome.runtime.sendMessage({ type: "record_password_hint", hints }, () => { void chrome.runtime.lastError; });
      }
    } catch { }
  }, 800);
})();
