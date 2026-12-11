"use strict";

const element = id => document.getElementById(id);
const link = element("link");
const formats = element("formats");
const transfer = element("transfer");
const ring = element("ring");
const chart = element("chart");
const motion = matchMedia("(prefers-reduced-motion: reduce)");

let currentVideo = null;
let pendingLink = "";
let lookupTimer;
let active = false;
let currentPhase = "idle";
let progress = 0;
let displayProgress = 0;
let hasProgress = false;
let transferAction = "";
let speedSamples = [];
let lastSample = 0;

function post(action, data = {}) {
  window.webkit.messageHandlers.downloader.postMessage({ action, ...data });
}

function timeLabel(value) {
  if (value == null) return "—";
  const seconds = Math.max(0, Math.round(value));
  if (seconds >= 3600) return `${Math.floor(seconds / 3600)}h ${Math.floor(seconds / 60) % 60}m`;
  if (seconds >= 60) return `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
  return `${seconds}s`;
}

function durationLabel(value) {
  const seconds = Math.round(value);
  const minutes = Math.floor(seconds / 60);
  const tail = String(seconds % 60).padStart(2, "0");
  if (minutes < 60) return `${minutes}:${tail}`;
  return `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, "0")}:${tail}`;
}

function byteLabel(value) {
  if (value == null) return "—";
  if (value < 1024) return `${Math.round(value)} B`;
  const mb = value / 1048576;
  if (mb < 1) return `${Math.round(value / 1024)} KB`;
  if (mb < 1024) return `${mb < 10 ? mb.toFixed(1) : Math.round(mb)} MB`;
  return `${(mb / 1024).toFixed(2)} GB`;
}

function linkMessage(message = "") {
  element("linkMessage").textContent = message;
  element("linkMessage").hidden = !message;
}

function setAction(action, label = "") {
  transferAction = action;
  element("transferAction").hidden = !action;
  element("transferAction").textContent = label;
}

function setPhase(phase, badge, caption, title, detail) {
  if (currentPhase !== phase || element("statusTitle").textContent !== title) {
    element("announcement").textContent = [title, detail].filter(Boolean).join(". ");
  }
  currentPhase = phase;
  transfer.dataset.state = phase;
  element("phase").querySelector("b").textContent = badge;
  element("ringCaption").textContent = caption;
  element("statusTitle").textContent = title;
  element("statusTitle").title = title;
  element("statusDetail").textContent = detail;
  updateRingLabel();
}

function updateRingLabel() {
  const counter = element("ringNumber");
  counter.hidden = !hasProgress;
  counter.firstElementChild.textContent = Math.round(progress * 100);
  const icon = element("ringIcon");
  icon.hidden = hasProgress;
  const symbols = { success: "check", error: "alert" };
  icon.className = `icon icon-${symbols[currentPhase] || "download"}`;
}

function clearTransfer() {
  progress = 0;
  displayProgress = 0;
  hasProgress = false;
  speedSamples = [];
  lastSample = 0;
  element("bytes").textContent = "—";
  element("bytes").removeAttribute("title");
  element("speed").textContent = "—";
  element("remaining").textContent = "—";
  setAction("");
  drawChart();
}

function updateControls() {
  const choice = formats.querySelector("input:checked");
  link.readOnly = active;
  element("paste").disabled = active;
  element("folder").disabled = active;
  for (const radio of formats.querySelectorAll("input")) radio.disabled = active;
  element("download").disabled = active || !choice || !currentVideo;
  element("downloadLabel").textContent = active ? "Download in progress" : "Download video";
}

function showPreview(video, loading = false) {
  currentVideo = video;
  const title = element("videoTitle");
  title.textContent = video?.title || (loading ? "Looking up video…" : "Video preview");
  title.title = video?.title || "";
  element("videoMeta").textContent = video?.author || (loading ? "Reading available video qualities." : "Add a link to load the video.");
  const thumbnail = element("thumbnail");
  thumbnail.hidden = !video?.thumbnail;
  if (video?.thumbnail) thumbnail.src = video.thumbnail;
  else thumbnail.removeAttribute("src");
  const duration = element("videoDuration");
  duration.hidden = !video?.duration;
  if (video?.duration) duration.textContent = durationLabel(video.duration);

  formats.replaceChildren();
  if (!video?.options.length) {
    const placeholder = document.createElement("div");
    placeholder.className = "format-placeholder";
    const icon = document.createElement("span");
    icon.className = "icon icon-screen";
    placeholder.append(icon, loading ? "Finding available resolutions…" : "Available resolutions will appear here.");
    formats.append(placeholder);
  } else {
    for (const option of video.options) {
      const label = document.createElement("label");
      label.className = "format";
      const input = document.createElement("input");
      input.type = "radio";
      input.name = "quality";
      input.value = option.key;
      input.checked = option.key === video.defaultKey;
      input.addEventListener("change", updateControls);
      const resolution = document.createElement("strong");
      resolution.textContent = `${option.height}p`;
      const description = document.createElement("small");
      description.textContent = [option.ext.toUpperCase(), option.fps > 30 ? `${option.fps} fps` : ""].filter(Boolean).join(" · ");
      const size = document.createElement("span");
      size.className = "size";
      size.textContent = option.bytes ? `${option.estimated ? "≈" : ""}${byteLabel(option.bytes)}` : "";
      label.append(input, resolution, description, size);
      formats.append(label);
    }
    formats.querySelector("input:checked")?.closest(".format").scrollIntoView({ block: "nearest" });
  }
  updateControls();
}

function inspect(force = false) {
  clearTimeout(lookupTimer);
  const candidate = link.value.trim();
  if (active || (!force && candidate === pendingLink)) return;
  pendingLink = candidate;
  linkMessage();
  if (!candidate) {
    post("clear");
    showPreview(null);
    setPhase("idle", "Standby", "Ready for a link", "No active download", "Transfer details will appear here.");
    return;
  }
  showPreview(null, true);
  setPhase("loading", "Checking link", "Reading video", "Fetching video details", "Checking available resolutions.");
  post("inspect", { url: candidate });
}

function clearEditedLink() {
  if (active || link.value.trim() === pendingLink) return;
  pendingLink = null;
  clearTransfer();
  showPreview(null);
  linkMessage();
  setPhase("idle", "Standby", "Ready for a link", "No active download", "Transfer details will appear here.");
}

link.addEventListener("input", () => {
  clearTimeout(lookupTimer);
  clearEditedLink();
  lookupTimer = setTimeout(inspect, 420);
});
element("linkForm").addEventListener("submit", event => {
  event.preventDefault();
  inspect(!currentVideo && currentPhase !== "loading");
});
element("paste").addEventListener("click", () => post("paste"));
element("folder").addEventListener("click", () => post("folder"));
element("transferAction").addEventListener("click", () => {
  const action = transferAction;
  if (!action) return;
  if (action === "cancel") {
    setAction("");
    setPhase("stopping", "Cancelling", "Stopping…", "Cancelling download", "Cleaning up the partial file.");
  }
  post(action);
});
element("download").addEventListener("click", () => {
  const quality = formats.querySelector("input:checked");
  if (!quality || active || !currentVideo) return;
  active = true;
  clearTransfer();
  setAction("cancel", "Cancel");
  updateControls();
  setPhase("starting", "Starting", "Starting download", currentVideo.title, "Connecting to YouTube.");
  post("download", { quality: quality.value });
});
element("thumbnail").addEventListener("error", () => { element("thumbnail").hidden = true; });

window.receiveFromMac = json => {
  const event = JSON.parse(json);
  switch (event.type) {
    case "folder":
      element("folderName").textContent = event.name;
      element("folder").title = event.path;
      break;
    case "paste":
      if (active) break;
      if (!event.text) {
        linkMessage("The clipboard is empty. Copy a YouTube link first.");
        break;
      }
      link.value = event.text;
      clearEditedLink();
      inspect(currentPhase !== "loading");
      break;
    case "video":
      if (event.input !== link.value.trim()) break;
      showPreview(event.video);
      setPhase("ready", "Ready", "Ready to download", "Video ready", "Choose a quality, then download.");
      break;
    case "lookupError":
      if (event.input !== link.value.trim()) break;
      showPreview(null);
      linkMessage(event.message);
      setPhase("error", "Check link", "Link unavailable", "Couldn’t load the video", "Check the message beside the link.");
      break;
    case "progress": {
      if (currentPhase === "stopping") break;
      if (event.fraction != null) {
        hasProgress = true;
        progress = Math.max(progress, Math.min(0.99, event.fraction));
      }
      element("bytes").textContent = byteLabel(event.bytes);
      if (event.total != null && event.total >= event.bytes) {
        element("bytes").textContent += ` / ${byteLabel(event.total)}`;
      }
      element("bytes").title = element("bytes").textContent;
      element("speed").textContent = event.speed != null ? `${byteLabel(event.speed)}/s` : "—";
      element("remaining").textContent = timeLabel(event.eta);
      if (event.speed != null && performance.now() - lastSample >= 300) {
        speedSamples.push(event.speed);
        speedSamples = speedSamples.slice(-36);
        lastSample = performance.now();
        drawChart();
      }
      setPhase("downloading", "Downloading", "Downloading video", currentVideo.title, event.track || "Receiving data.");
      break;
    }
    case "finalizing":
      if (currentPhase === "stopping") break;
      hasProgress = false;
      element("speed").textContent = "—";
      element("remaining").textContent = "—";
      setPhase("finalizing", "Finalizing", "Saving file", currentVideo.title, "Preparing the video file.");
      break;
    case "finished":
      active = false;
      hasProgress = true;
      progress = 1;
      element("bytes").textContent = byteLabel(event.bytes);
      element("bytes").title = element("bytes").textContent;
      element("speed").textContent = "—";
      element("remaining").textContent = "—";
      setPhase("success", "Complete", "Download complete", event.name, "Saved to " + event.folder + ".");
      setAction("reveal", "Show in Finder");
      updateControls();
      break;
    case "downloadError":
    case "cancelled": {
      const cancelled = event.type === "cancelled";
      active = false;
      clearTransfer();
      setPhase(cancelled ? "cancelled" : "error", cancelled ? "Cancelled" : "Try again",
        cancelled ? "Download cancelled" : "Download failed", cancelled ? "Download cancelled" : "Couldn’t download the video",
        event.message);
      updateControls();
      break;
    }
  }
};

function canvasContext(canvas) {
  const bounds = canvas.getBoundingClientRect();
  const ratio = Math.min(devicePixelRatio || 1, 3);
  const width = Math.round(bounds.width * ratio);
  const height = Math.round(bounds.height * ratio);
  if (canvas.width !== width || canvas.height !== height) {
    canvas.width = width;
    canvas.height = height;
  }
  const ctx = canvas.getContext("2d");
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  ctx.clearRect(0, 0, bounds.width, bounds.height);
  return [ctx, bounds.width, bounds.height];
}

function drawRing(time) {
  const [ctx, width, height] = canvasContext(ring);
  const cx = width / 2;
  const cy = height / 2;
  const radius = Math.min(87, height * .347);
  const outer = radius + 20;
  const start = -Math.PI / 2;
  const tau = Math.PI * 2;
  const hasError = currentPhase === "error";
  const currentColor = hasError ? "255, 162, 145" : "109, 233, 192";
  const isMoving = ["loading", "starting", "downloading", "finalizing"].includes(currentPhase);
  if (motion.matches) displayProgress = progress;
  else displayProgress += (progress - displayProgress) * .16;

  const glow = ctx.createRadialGradient(cx, cy, 8, cx, cy, outer * 1.55);
  glow.addColorStop(0, `rgba(${currentColor}, .12)`);
  glow.addColorStop(.68, `rgba(${currentColor}, .052)`);
  glow.addColorStop(1, `rgba(${currentColor}, 0)`);
  ctx.fillStyle = glow;
  ctx.fillRect(0, 0, width, height);

  ctx.fillStyle = "#b5eedd20";
  for (let x = cx % 16; x < width; x += 16) {
    for (let y = cy % 16; y < height; y += 16) {
      if (Math.hypot(x - cx, y - cy) > radius - 3) ctx.fillRect(x, y, 1, 1);
    }
  }

  for (let index = 0; index < 72; index++) {
    const angle = start + tau * index / 72;
    const selected = displayProgress > index / 72;
    const majorTick = index % 6 === 0;
    const inner = outer - (majorTick ? 8 : 4);
    ctx.strokeStyle = selected ? `rgba(${currentColor}, .82)` : majorTick ? "#a1d3c582" : "#a1d3c53b";
    ctx.lineWidth = majorTick ? 1.3 : 1;
    ctx.beginPath();
    ctx.moveTo(cx + Math.cos(angle) * inner, cy + Math.sin(angle) * inner);
    ctx.lineTo(cx + Math.cos(angle) * outer, cy + Math.sin(angle) * outer);
    ctx.stroke();
  }

  function circle(r, from, to, color, lineWidth) {
    ctx.beginPath();
    ctx.arc(cx, cy, r, from, to);
    ctx.strokeStyle = color;
    ctx.lineWidth = lineWidth;
    ctx.stroke();
  }

  circle(radius - 11, 0, tau, "#aee4d03b", 1);
  circle(radius, 0, tau, "#7dbdaa40", 5);
  const angle = start + tau * displayProgress;
  const glowGradient = ctx.createLinearGradient(cx - radius, cy + radius, cx + radius, cy - radius);
  glowGradient.addColorStop(0, "#42b999");
  glowGradient.addColorStop(1, "#baffea");
  ctx.lineCap = "round";
  if (hasProgress || currentPhase === "success") {
    ctx.shadowBlur = 14;
    ctx.shadowColor = "#68e9bd";
    circle(radius, start, angle, glowGradient, 5);
    ctx.shadowBlur = 0;
    ctx.fillStyle = "#d5ffee";
    ctx.beginPath();
    ctx.arc(cx + Math.cos(angle) * radius, cy + Math.sin(angle) * radius, 3.4, 0, tau);
    ctx.fill();
  } else {
    const sweep = isMoving && !motion.matches ? start + (time / 780) % tau : start - .38;
    circle(radius, sweep, sweep + (isMoving ? .88 : .76), `rgba(${currentColor}, ${isMoving ? .9 : .43})`, 4.2);
  }
}

function drawChart() {
  const [ctx, width, height] = canvasContext(chart);
  const top = Math.max(...speedSamples, 0);
  const maxLabel = element("historyMax");
  maxLabel.hidden = top === 0;
  if (top) maxLabel.textContent = byteLabel(top) + "/s peak";
  ctx.strokeStyle = "#91c9b72a";
  ctx.lineWidth = 1;
  ctx.beginPath();
  for (let row = 1; row <= 3; row++) {
    const y = Math.round(row * height / 4) + .5;
    ctx.moveTo(0, y);
    ctx.lineTo(width, y);
  }
  for (let x = 20; x < width; x += 32) {
    ctx.moveTo(x + .5, 0);
    ctx.lineTo(x + .5, height);
  }
  ctx.stroke();
  if (!top) return;

  const samples = [0, ...speedSamples];
  const coordinates = samples.map((speed, index) => [
    index * width / (samples.length - 1), height - 3 - speed / top * (height - 8)
  ]);
  function drawLine() {
    ctx.beginPath();
    for (const [x, y] of coordinates) ctx.lineTo(x, y);
  }
  drawLine();
  ctx.lineTo(width, height);
  ctx.lineTo(0, height);
  ctx.closePath();
  const gradient = ctx.createLinearGradient(0, 0, 0, height);
  gradient.addColorStop(0, "#7feed196");
  gradient.addColorStop(1, "#65e3be0d");
  ctx.fillStyle = gradient;
  ctx.fill();
  drawLine();
  ctx.strokeStyle = "#87f1d0";
  ctx.lineWidth = 1.4;
  ctx.stroke();
}

let lastDraw = -100;
let previousRingFrame = "";
function animate(time) {
  const frame = [currentPhase, progress, hasProgress, ring.clientWidth, ring.clientHeight, motion.matches].join("|");
  const moving = ["loading", "starting", "downloading", "finalizing"].includes(currentPhase);
  if (frame !== previousRingFrame || (!motion.matches && (moving || Math.abs(displayProgress - progress) > .0005) && time - lastDraw > 25)) {
    drawRing(time);
    lastDraw = time;
    previousRingFrame = frame;
  }
  requestAnimationFrame(animate);
}

new ResizeObserver(drawChart).observe(chart);
requestAnimationFrame(animate);
post("ready");
