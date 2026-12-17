const $ = id => document.getElementById(id);
let selectedType = "all";
let chosenFiles = [];
let searchItems = [];

document.querySelectorAll(".tab").forEach(button => button.addEventListener("click", () => {
  document.querySelectorAll(".tab").forEach(tab => tab.classList.toggle("active", tab === button));
  ["search", "playlist", "convert"].forEach(name => $(name + "-panel").classList.toggle("hidden", name !== button.dataset.tab));
}));

document.querySelectorAll(".filter").forEach(button => button.addEventListener("click", () => {
  document.querySelectorAll(".filter").forEach(filter => filter.classList.toggle("active", filter === button));
  selectedType = button.dataset.type;
  renderSearchResults();
}));

function addLink(container, href, label, primary = false) {
  if (!href) return;
  const link = document.createElement("a");
  link.href = href;
  link.target = "_blank";
  link.rel = "noopener noreferrer";
  link.className = primary ? "small-action" : "small-action secondary";
  link.textContent = label;
  container.append(link);
}

function addResult(container, item, source) {
  const card = document.createElement("article");
  card.className = "result-card";
  const img = document.createElement("img");
  img.className = "cover";
  img.src = item.thumbnail || "";
  img.alt = "";
  img.loading = "lazy";
  const body = document.createElement("div");
  body.className = "result-body";
  const title = document.createElement("div");
  title.className = "result-title";
  title.textContent = item.title || "ללא כותרת";
  const creator = document.createElement("div");
  creator.className = "result-sub";
  creator.textContent = [item.creator, item.album].filter(Boolean).join(" · ");
  const tag = document.createElement("span");
  tag.className = "source-tag";
  tag.textContent = source;
  body.append(title, creator, tag);

  const permission = document.createElement("div");
  permission.className = "permission-status";
  permission.setAttribute("role", "status");
  if (source === "Jamendo") {
    const allowed = item.downloadAllowed === true && Boolean(item.downloadUrl);
    permission.classList.add(allowed ? "permission-allowed" : "permission-denied");
    permission.textContent = allowed ? "הורדה זמינה לפי נתוני המקור" : "הורדה אינה זמינה במקור";
  } else if (source === "YouTube") {
    permission.classList.add("permission-unknown");
    permission.textContent = "הרשאת הורדה אינה מאומתת";
  } else if (source === "iTunes") {
    permission.classList.add("permission-preview");
    permission.textContent = "האזנה לתצוגה מקדימה בלבד";
  } else {
    permission.classList.add("permission-unknown");
    permission.textContent = "סטטוס ההרשאה אינו ידוע";
  }
  body.append(permission);

  if (item.previewUrl) {
    const audio = document.createElement("audio");
    audio.controls = true;
    audio.preload = "none";
    audio.src = item.previewUrl;
    audio.className = "preview";
    body.append(audio);
  }
  const actions = document.createElement("div");
  actions.className = "result-actions";
  if (source === "Jamendo" && item.downloadAllowed === true && item.downloadUrl)
    addLink(actions, item.downloadUrl, "הורדה", true);
  if (source === "Jamendo") addLink(actions, item.license, "בדיקת רישיון");
  addLink(actions, item.url, "פתיחה במקור");
  body.append(actions);
  card.append(img, body);
  container.append(card);
}

function renderSearchResults() {
  const results = $("search-results");
  results.replaceChildren();
  const visible = searchItems.filter(({ item }) => selectedType === "all" ||
    (selectedType === "songs" && item.kind === "song") ||
    (selectedType === "videos" && item.kind === "video") ||
    (selectedType === "playlists" && item.kind === "playlist"));
  visible.forEach(({ item, source }) => addResult(results, item, source));
}

async function readResponse(response) {
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.error || data.detail || `הבקשה נכשלה (${response.status})`);
  return data;
}

async function search() {
  const query = $("search-query").value.trim();
  if (!query) { $("search-status").textContent = "יש להזין מילות חיפוש."; return; }
  const button = $("search-button");
  button.disabled = true;
  $("search-status").textContent = "מחפש ב-YouTube, iTunes וב-Jamendo…";
  $("search-results").replaceChildren();
  try {
    const data = await readResponse(await fetch(`/api/search?q=${encodeURIComponent(query)}&type=all`));
    searchItems = [];
    for (const [key, source] of [["youtube", "YouTube"], ["itunes", "iTunes"], ["jamendo", "Jamendo"]]) {
      const result = data[key];
      (result?.items || []).forEach(item => searchItems.push({ item, source }));
    }
    renderSearchResults();
    const issues = [data.youtube, data.itunes, data.jamendo].filter(result => result?.message).map(result => result.message);
    const shownCount = $("search-results").childElementCount;
    if (!shownCount) {
      const empty = document.createElement("p");
      empty.className = "source-note";
      empty.textContent = "לא נמצאו תוצאות מתאימות. אפשר לנסות מילות חיפוש אחרות.";
      $("search-results").append(empty);
    }
    $("search-status").textContent = issues.length ? `${shownCount} תוצאות מוצגות. ${issues.join(" ")}` : `${shownCount} תוצאות מוצגות.`;
  } catch (error) { $("search-status").textContent = error.message; }
  finally { button.disabled = false; }
}

$("search-button").addEventListener("click", search);
$("search-query").addEventListener("keydown", event => { if (event.key === "Enter") search(); });

$("load-playlist").addEventListener("click", async () => {
  const url = $("playlist-url").value.trim();
  const button = $("load-playlist");
  const status = $("playlist-status");
  const results = $("playlist-results");
  if (!url) { status.textContent = "יש להדביק קישור לפלייליסט."; return; }
  button.disabled = true;
  status.textContent = "טוען פרטי פלייליסט…";
  results.replaceChildren();
  try {
    const data = await readResponse(await fetch(`/api/playlist?url=${encodeURIComponent(url)}`));
    if (data.title) {
      const heading = document.createElement("div");
      heading.className = "playlist-heading";
      if (data.thumbnail) {
        const cover = document.createElement("img"); cover.src = data.thumbnail; cover.alt = "";
        heading.append(cover);
      }
      const title = document.createElement("strong"); title.textContent = data.title; heading.append(title);
      results.append(heading);
    }
    for (const item of data.items || []) {
      const row = document.createElement("article"); row.className = "track";
      const image = document.createElement("img"); image.src = item.thumbnail || ""; image.alt = "";
      const details = document.createElement("div");
      const name = document.createElement("div"); name.className = "track-title"; name.textContent = item.title;
      const channel = document.createElement("div"); channel.className = "track-channel"; channel.textContent = item.channel || "";
      if (item.duration) channel.textContent += ` · ${item.duration}`;
      details.append(name, channel); row.append(image, details); addLink(row, item.watchUrl, "צפייה ב-YouTube"); results.append(row);
    }
    status.textContent = data.note || `${data.items?.length || 0} פריטים נטענו. המערכת מציגה מידע בלבד ואינה מורידה מדיה.`;
  } catch (error) { status.textContent = error.message; }
  finally { button.disabled = false; }
});

function updateSelectedFiles(files) {
  chosenFiles = Array.from(files).slice(0, 20);
  const list = $("selected-files"); list.replaceChildren();
  chosenFiles.forEach(file => {
    const pill = document.createElement("div"); pill.className = "file-pill";
    const name = document.createElement("span"); name.textContent = file.name;
    const size = document.createElement("span"); size.textContent = `${(file.size / 1024 / 1024).toFixed(1)} MB`;
    pill.append(name, size); list.append(pill);
  });
  $("convert-button").disabled = chosenFiles.length === 0;
  if (files.length > 20) $("convert-status").textContent = "ניתן לבחור עד 20 קבצים.";
}

$("media-files").addEventListener("change", event => updateSelectedFiles(event.target.files));
const dropzone = $("dropzone");
dropzone.addEventListener("dragover", event => { event.preventDefault(); dropzone.classList.add("dragging"); });
dropzone.addEventListener("dragleave", () => dropzone.classList.remove("dragging"));
dropzone.addEventListener("drop", event => { event.preventDefault(); dropzone.classList.remove("dragging"); updateSelectedFiles(event.dataTransfer.files); });

$("convert-button").addEventListener("click", async () => {
  const button = $("convert-button");
  const status = $("convert-status");
  const form = new FormData();
  chosenFiles.forEach(file => form.append("files", file));
  form.append("quality", $("quality").value);
  button.disabled = true; status.textContent = "ממיר קבצים…";
  try {
    const response = await fetch("/api/convert", { method: "POST", body: form });
    if (!response.ok) await readResponse(response);
    const blob = await response.blob();
    const disposition = response.headers.get("Content-Disposition") || "";
    const filename = disposition.match(/filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i);
    const downloadName = decodeURIComponent(filename?.[1] || filename?.[2] || (chosenFiles.length > 1 ? "Ravivo-Converted.zip" : "converted.mp3"));
    const link = document.createElement("a"); link.href = URL.createObjectURL(blob); link.download = downloadName;
    document.body.append(link); link.click(); link.remove(); URL.revokeObjectURL(link.href);
    status.textContent = "ההמרה הסתיימה וההורדה החלה.";
  } catch (error) { status.textContent = error.message; }
  finally { button.disabled = chosenFiles.length === 0; }
});
