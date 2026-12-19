(() => {
  if (window.__shielddmMseHooked) return;
  window.__shielddmMseHooked = true;

  if (typeof MediaSource === "undefined" || !MediaSource.prototype?.addSourceBuffer) {
    return;
  }

  window.__shielddmMseStats = { videoBytes: 0, audioBytes: 0, buffers: 0 };

  const origAddSourceBuffer = MediaSource.prototype.addSourceBuffer;
  MediaSource.prototype.addSourceBuffer = function (mimeType) {
    const sb = origAddSourceBuffer.apply(this, arguments);
    try {
      const mime = String(mimeType || "");
      window.__shielddmMseStats.buffers++;
      window.postMessage(
        {
          source: "shielddm-mse",
          mimeType: mime,
          pageUrl: location.href
        },
        "*"
      );

      if (sb && typeof sb.appendBuffer === "function" && !sb.__shielddmHooked) {
        sb.__shielddmHooked = true;
        const origAppend = sb.appendBuffer;
        sb.appendBuffer = function (data) {
          try {
            const len = data?.byteLength || 0;
            if (mime.includes("audio")) window.__shielddmMseStats.audioBytes += len;
            else window.__shielddmMseStats.videoBytes += len;
          } catch { }
          return origAppend.apply(this, arguments);
        };
      }
    } catch {
      // Ignore cross-origin errors
    }
    return sb;
  };
})();
