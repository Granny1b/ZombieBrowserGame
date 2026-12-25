// The developer dashboard (ADR 022). Plain JavaScript, no libraries, no build step.
// Every piece of data goes into the page as text (textContent), never as HTML: account and character names are typed by
// players. The key stays in this tab's sessionStorage and goes only into the Authorization header of our own API.

const BASE = "/api/admin/ops/data";
const KEY = "zgz.ops.key";
const view = document.getElementById("view");
const forget = document.getElementById("forget");
let refreshTimer = 0;
let routeNo = 0;

// ------------------------------------------------------------------ small helpers

/** Makes an element. Children that are strings become text nodes; null and false are skipped. */
function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [name, value] of Object.entries(attrs || {})) {
    if (value === null || value === undefined || value === false) continue;
    if (name.startsWith("on")) el.addEventListener(name.slice(2), value);
    else if (name === "class") el.className = value;
    else if (name === "href") el.setAttribute("href", safeHref(value));
    else el.setAttribute(name, String(value));
  }
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    el.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return el;
}

/** Only links inside the dashboard. */
function safeHref(value) {
  const text = String(value);
  return text.startsWith("#/") ? text : "#/";
}

function link(href, text) {
  return h("a", { href }, text);
}

/** Replaces the page. Skips null and false, which replaceChildren would show as the text "null" and "false". */
function show(...nodes) {
  view.replaceChildren(...nodes.flat(Infinity).filter(n => n !== null && n !== undefined && n !== false));
}

function time(value) {
  if (!value) return "–";
  const date = new Date(value);
  return date.toLocaleString(undefined, { dateStyle: "short", timeStyle: "medium" });
}

function ago(value, now) {
  if (!value) return "never";
  const seconds = Math.round(((now ? new Date(now) : new Date()) - new Date(value)) / 1000);
  if (seconds < 0) return "in " + span(-seconds);
  return span(seconds) + " ago";
}

function span(seconds) {
  if (seconds < 90) return seconds + " s";
  if (seconds < 90 * 60) return Math.round(seconds / 60) + " min";
  if (seconds < 36 * 3600) return Math.round(seconds / 3600) + " h";
  return Math.round(seconds / 86400) + " days";
}

function bytes(n) {
  if (n < 1024) return n + " B";
  if (n < 1024 * 1024) return (n / 1024).toFixed(0) + " KB";
  if (n < 1024 * 1024 * 1024) return (n / 1024 / 1024).toFixed(1) + " MB";
  return (n / 1024 / 1024 / 1024).toFixed(2) + " GB";
}

function short(id) {
  return id ? String(id).slice(0, 8) : "–";
}

function until(value) {
  return value && new Date(value) > new Date() ? value : null;
}

function table(headers, rows, empty) {
  if (!rows.length) return h("p", { class: "muted" }, empty || "Nothing.");
  return h("table", {},
    h("thead", {}, h("tr", {}, headers.map(x => h("th", { class: x.endsWith(" ") ? "num" : null }, x.trim())))),
    h("tbody", {}, rows.map(cells => h("tr", {}, cells.map(c =>
      c && c.num !== undefined ? h("td", { class: "num" }, c.num) : h("td", {}, c))))));
}

const num = value => ({ num: value });

function card(label, value, cls) {
  return h("div", { class: "card " + (cls || "") }, h("div", { class: "num" }, value), h("div", { class: "label" }, label));
}

function errorBox(text) {
  return h("div", { class: "error" }, text);
}

/** The alerts (ADR 022 D7), worst first. Only critical and warning ones go to the webhook; info is never sent. */
function alertList(alerts) {
  if (!alerts.length) return h("p", { class: "ok" }, "Nothing needs a look.");
  return h("div", { class: "alerts" }, alerts.map(a => h("div", { class: "alert " + a.level },
    h("div", {},
      h("span", { class: "badge " + (a.level === "critical" ? "bad" : a.level === "warning" ? "warn" : "") }, a.level),
      " ", h("span", { class: "title" }, a.title),
      a.link ? [" · ", link(a.link, "look")] : null),
    a.detail ? h("div", { class: "detail" }, a.detail) : null)));
}

function percent(part, whole) {
  return whole > 0 ? Math.round(100 * part / whole) : 0;
}

function fixed(value, digits) {
  return value === null || value === undefined ? "–" : Number(value).toFixed(digits);
}

// ------------------------------------------------------------------ the key and the API

class KeyError extends Error {}

async function api(path) {
  const key = sessionStorage.getItem(KEY);
  if (!key) throw new KeyError("No key yet.");
  // "/overview" is a dashboard route; a whole path ("/api/content/versions") is used as it is.
  const response = await fetch(path.startsWith("/api/") ? path : BASE + path, {
    headers: { Authorization: "Bearer " + key, Accept: "application/json" },
    cache: "no-store",
    credentials: "omit",
    referrerPolicy: "no-referrer",
  });
  if (response.status === 401) {
    sessionStorage.removeItem(KEY);
    throw new KeyError("The API did not accept this key.");
  }
  let body = null;
  try { body = await response.json(); } catch { /* not JSON */ }
  if (!response.ok) {
    throw new Error((body && body.error) || ("The API answered " + response.status + "."));
  }
  return body;
}

function keyScreen(message) {
  forget.hidden = true;
  const input = h("input", { type: "password", autocomplete: "off", spellcheck: "false", placeholder: "OPS_TOKEN from infra/.env on the VM" });
  const use = () => {
    const value = input.value.trim();
    if (!value) return;
    sessionStorage.setItem(KEY, value);
    route();
  };
  input.addEventListener("keydown", e => { if (e.key === "Enter") use(); });
  show(h("div", { class: "keybox" },
    h("h1", {}, "Dashboard key"),
    message ? h("p", { class: "bad" }, message) : null,
    h("p", { class: "note" },
      "Paste the OPS_TOKEN value. It stays in this browser tab only and is forgotten when the tab closes."),
    h("div", { class: "row" }, input, h("button", { type: "button", onclick: use }, "Use key"))));
  input.focus();
}

forget.addEventListener("click", () => {
  sessionStorage.removeItem(KEY);
  route(); // stops the refresh and every answer still on its way, then shows the key screen
});

// ------------------------------------------------------------------ views

async function overview(no) {
  const o = await api("/overview");
  if (no !== routeNo) return;
  const c = o.counts;
  const runs = o.openRuns.map(r => [
    link("#/run/" + r.id, r.serverId),
    r.mapId,
    h("span", { class: "mono" }, r.build),
    h("span", { title: time(r.startedAt) }, ago(r.startedAt, o.serverTime)),
    h("span", { title: time(r.lastSeenAt), class: r.lost ? "bad" : "" }, ago(r.lastSeenAt, o.serverTime)),
    num(r.inWorld),
    r.lost ? h("span", { class: "badge bad" }, "lost") : h("span", { class: "badge ok" }, "running"),
  ]);
  show(
    h("h1", {}, "Overview"),
    h("p", { class: "muted" }, "API " + o.apiVersion + " · server time " + time(o.serverTime) + " · refreshes every 10 s"),
    h("h2", {}, "Needs a look"),
    alertList(o.alerts),
    h("h2", {}, "Game servers"),
    table(["Server", "Map", "Build", "Started", "Last heard", "In world ", "State"], runs, "No game server is running."),
    h("p", { class: "note" }, "A run is lost when the API has not heard from it for " + o.serverLostAfterSeconds
      + " s: its players may then take their characters to another server."),
    h("h2", {}, "Now"),
    h("div", { class: "cards" },
      card("in the world", c.inWorldNow),
      card("logged in (active logins)", c.loginsActive),
      card("parties", c.parties),
      card("bug reports, last 24 h", link("#/reports", String(o.reportsLastDay))),
      card("save refusals, last 24 h", o.refusalsLastDay, o.refusalsLastDay > 0 ? "alert" : ""),
      card("banned", c.bannedNow),
      card("muted", c.mutedNow)),
    o.latestRefusal
      ? h("p", {}, "Latest refusal: ", link("#/refusal/" + o.latestRefusal.id, "#" + o.latestRefusal.id),
        " · " + ago(o.latestRefusal.at, o.serverTime) + " · ", h("span", { class: "mono" }, o.latestRefusal.error))
      : null,
    h("h2", {}, "Totals"),
    h("div", { class: "cards" },
      card("accounts", c.accounts),
      card("admins", c.admins),
      card("characters", c.characters),
      card("items", c.items)),
    h("h2", {}, "Content"),
    o.latestContent
      ? h("p", {}, "Latest version ", link("#/content", "#" + o.latestContent.id), " by " + o.latestContent.publishedBy
        + ", " + time(o.latestContent.publishedAt) + (o.latestContent.notes ? " · " + o.latestContent.notes : ""))
      : h("p", { class: "muted" }, "No content version published yet."),
    h("h2", {}, "Database tables"),
    table(["Table", "Rows (estimate) ", "Size "], o.tables.map(t => [t.name, num(t.rowsEstimate.toLocaleString()), num(bytes(t.bytes))])),
  );
  refreshTimer = setTimeout(() => run(no, overview), 10000);
}

function runRow(r) {
  return [
    link("#/run/" + r.id, short(r.id)),
    r.serverId,
    r.mapId,
    h("span", { class: "mono" }, r.build),
    time(r.startedAt),
    r.endedAt ? time(r.endedAt) : (r.lost ? h("span", { class: "bad" }, "lost") : h("span", { class: "ok" }, "running")),
    r.endReason || "",
    num(r.inWorld),
    num(r.lastJournalSeq),
  ];
}

async function runs(no, params) {
  const before = params.get("before");
  const beforeId = params.get("beforeId");
  const list = await api("/runs" + (before ? "?before=" + encodeURIComponent(before) + (beforeId ? "&beforeId=" + encodeURIComponent(beforeId) : "") : ""));
  if (no !== routeNo) return;
  show(
    h("h1", {}, "Runs"),
    h("p", { class: "muted" }, "Every start of a game server, newest first."),
    table(["Run", "Server", "Map", "Build", "Started", "Ended", "Why", "In world ", "Journal seq "], list.runs.map(runRow)),
    list.next ? h("p", {}, link("#/runs?before=" + encodeURIComponent(list.next) + "&beforeId=" + encodeURIComponent(list.nextId), "Older runs →")) : null);
}

function sessionRows(sessions, showRun) {
  return sessions.map(s => [
    link("#/account/" + s.accountId, s.characterName),
    link("#/account/" + s.accountId, s.accountName),
    showRun ? link("#/run/" + s.runId, "server " + s.serverId + " · " + short(s.runId)) : null,
    time(s.startedAt),
    s.endedAt ? time(s.endedAt) : h("span", { class: "ok" }, "in the world"),
    s.endReason || "",
  ].filter(x => x !== null));
}

function refusalRows(refusals) {
  return refusals.map(r => [
    link("#/refusal/" + r.id, "#" + r.id),
    link("#/run/" + r.runId, short(r.runId)),
    num(r.firstSeq),
    time(r.at),
    h("span", { class: "mono" }, r.error),
  ]);
}

async function runDetail(no, params, id) {
  const d = await api("/runs/" + encodeURIComponent(id));
  if (no !== routeNo) return;
  const r = d.run;
  show(
    h("h1", {}, "Run on server " + r.serverId),
    h("p", { class: "muted mono" }, r.id),
    table(["Map", "Build", "Started", "Last heard", "Ended", "Journal seq "], [[
      r.mapId, h("span", { class: "mono" }, r.build), time(r.startedAt), time(r.lastSeenAt),
      r.endedAt ? time(r.endedAt) + " (" + (r.endReason || "") + ")" : (r.lost ? h("span", { class: "bad" }, "lost") : h("span", { class: "ok" }, "running")),
      num(r.lastJournalSeq)]]),
    h("p", {}, link("#/items/world/" + r.id, d.itemsInWorld + " items lie in this run's world")),
    h("h2", {}, "Characters in this run"),
    table(["Character", "Account", "Joined", "Left", "Why"], sessionRows(d.sessions, false), "Nobody joined."),
    d.moreSessions ? h("p", { class: "note" }, "Only the newest sessions are shown.") : null,
    h("h2", {}, "Refused save batches"),
    table(["Refusal", "Run", "First seq ", "When", "Error"], refusalRows(d.refusals), "None. Good."));
}

async function refusals(no, params) {
  const beforeId = params.get("beforeId");
  const list = await api("/refusals" + (beforeId ? "?beforeId=" + encodeURIComponent(beforeId) : ""));
  if (no !== routeNo) return;
  show(
    h("h1", {}, "Refused save batches"),
    h("p", { class: "muted" }, "Journal batches the API refused as wrong. A game server stops saving after one: each needs a look."),
    table(["Refusal", "Run", "First seq ", "When", "Error"], refusalRows(list.refusals), "None. Good."),
    list.next ? h("p", {}, link("#/refusals?beforeId=" + list.next, "Older →")) : null);
}

async function refusalDetail(no, params, id) {
  const d = await api("/refusals/" + encodeURIComponent(id));
  if (no !== routeNo) return;
  const r = d.refusal;
  let payload = d.payload;
  if (d.payloadShownChars === d.payloadChars) {
    try { payload = JSON.stringify(JSON.parse(d.payload), null, 2); } catch { /* keep as stored */ }
  }
  show(
    h("h1", {}, "Refusal #" + r.id),
    table(["Run", "Server", "First seq ", "When"], [[link("#/run/" + r.runId, short(r.runId)), d.serverId, num(r.firstSeq), time(r.at)]]),
    h("h2", {}, "Error"),
    h("pre", {}, r.error),
    h("h2", {}, "The request as stored (" + d.payloadChars.toLocaleString() + " characters"
      + (d.payloadShownChars < d.payloadChars ? ", first " + d.payloadShownChars.toLocaleString() + " shown" : "") + ")"),
    h("pre", { class: "mono" }, payload));
}

async function players(no, params) {
  const q = (params.get("q") || "").trim();
  const input = h("input", { type: "text", value: q, placeholder: "Account or character name (start of it), or an id", spellcheck: "false" });
  const item = h("input", { type: "text", placeholder: "Item id (UUID)", spellcheck: "false" });
  const search = () => { location.hash = "#/players?q=" + encodeURIComponent(input.value.trim()); };
  const findItem = () => { if (item.value.trim()) location.hash = "#/item/" + encodeURIComponent(item.value.trim()); };
  input.addEventListener("keydown", e => { if (e.key === "Enter") search(); });
  item.addEventListener("keydown", e => { if (e.key === "Enter") findItem(); });
  const head = [
    h("h1", {}, "Players"),
    h("div", { class: "row" }, input, h("button", { type: "button", onclick: search }, "Search")),
    h("div", { class: "row" }, item, h("button", { type: "button", class: "quiet", onclick: findItem }, "Show item")),
  ];
  if (!q) {
    show(...head);
    input.focus();
    return;
  }
  const list = await api("/players?q=" + encodeURIComponent(q));
  if (no !== routeNo) return;
  show(...head,
    table(["Account", "Characters", "Role", "Made", "State"], list.players.map(p => [
      link("#/account/" + p.accountId, p.name),
      p.characters.map(c => c.name).join(", "),
      p.role === "admin" ? h("span", { class: "badge admin" }, "admin") : "player",
      time(p.createdAt),
      [p.inWorld ? h("span", { class: "badge ok" }, "in the world") : null,
        until(p.bannedUntil) ? h("span", { class: "badge bad" }, "banned") : null,
        until(p.mutedUntil) ? h("span", { class: "badge bad" }, "muted") : null],
    ]), "No account or character name starts with that."),
    list.more ? h("p", { class: "note" }, "More match: type more of the name.") : null);
}

/** Shell quoting for the copy-and-paste commands: single quotes, with ' written as '\''. */
function quote(text) {
  return "'" + String(text).replaceAll("'", "'\\''") + "'";
}

function command(text) {
  const code = h("code", { class: "mono" }, text);
  const copy = h("button", { type: "button", class: "quiet" }, "Copy");
  copy.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText(text);
      copy.textContent = "Copied";
    } catch {
      const range = document.createRange();
      range.selectNodeContents(code);
      getSelection().removeAllRanges();
      getSelection().addRange(range);
      copy.textContent = "Selected: press Ctrl+C";
    }
    setTimeout(() => { copy.textContent = "Copy"; }, 2000);
  });
  return h("div", { class: "cmd" }, code, copy);
}

async function account(no, params, id) {
  const d = await api("/accounts/" + encodeURIComponent(id));
  if (no !== routeNo) return;
  const a = d.account;
  const target = "account:" + a.name;
  const exec = "docker compose exec api dotnet Api.dll ";
  show(
    h("h1", {}, a.name,
      a.role === "admin" ? h("span", { class: "badge admin" }, "admin") : null,
      a.inWorld ? h("span", { class: "badge ok" }, "in the world") : null,
      until(a.bannedUntil) ? h("span", { class: "badge bad" }, "banned until " + time(a.bannedUntil)) : null,
      until(a.mutedUntil) ? h("span", { class: "badge bad" }, "muted until " + time(a.mutedUntil)) : null),
    h("p", { class: "muted mono" }, a.accountId),
    h("p", {}, "Made " + time(a.createdAt) + " · " + d.loginsActive + " active login(s)"
      + (d.lastLogin ? ", newest " + ago(d.lastLogin) : "") + " · ",
      link("#/items/stash/" + a.accountId, d.stashItems + " items in the stash")),
    h("h2", {}, "Characters"),
    table(["Name", "Made", "Deaths ", "Health ", "Last checkpoint", "Items ", "Item changes"], d.characters.map(c => [
      h("span", {}, c.name, h("span", { class: "muted mono" }, " " + short(c.id))),
      time(c.createdAt),
      num(c.deaths),
      num(c.stateAt ? (c.healthCentiHp / 100).toFixed(0) : "–"),
      c.stateAt ? time(c.stateAt) + " · " + c.mapId + " (" + c.posX.toFixed(0) + ", " + c.posY.toFixed(0) + ", " + c.posZ.toFixed(0) + ")"
        : (c.kitDue ? "new life, starter kit due" : "none"),
      num(link("#/items/character/" + c.id, String(c.items))),
      link("#/changes/" + c.id, "changes"),
    ]), "No characters."),
    h("h2", {}, "Recent sessions in the world"),
    table(["Character", "Account", "Run", "Joined", "Left", "Why"], sessionRows(d.sessions, true), "Never played."),
    h("h2", {}, "Party"),
    d.party
      ? table(["Member", "Ready", "Joined"], d.party.members.map(m => [
        h("span", {}, link("#/account/" + m.accountId, m.name), m.accountId === d.party.leaderAccountId ? h("span", { class: "badge" }, "leader") : null),
        m.ready ? "ready" : "", time(m.joinedAt)]))
      : h("p", { class: "muted" }, "Not in a party."),
    h("h2", {}, "Friends, requests and blocks"),
    table(["Account", "What", "Since"], d.relations.map(r => [
      link("#/account/" + r.accountId, r.name),
      r.kind === "friend" ? "friend" : (r.direction === "out" ? (r.kind === "blocked" ? "blocked by " + a.name : "asked by " + a.name)
        : (r.kind === "blocked" ? "blocks " + a.name : "asks " + a.name)),
      time(r.createdAt)]), "None."),
    h("h2", {}, "Moderation"),
    moderationTable(d.moderation),
    h("h2", {}, "Commands"),
    h("p", { class: "note" }, "The dashboard changes nothing. Run these on the VM in ~/ZombieGrandZ/infra (ADR 017, 019). "
      + "Replace the minutes and the reason. Admins cannot be banned or muted: take the role away first."),
    command(exec + "ban " + quote(target) + " 1440 " + quote("reason")),
    command(exec + "unban " + quote(target)),
    command(exec + "mute " + quote(target) + " 60 " + quote("reason")),
    command(exec + "unmute " + quote(target)),
    command(exec + "role " + quote(target) + (a.role === "admin" ? " player" : " admin")));
}

function moderationTable(entries) {
  return table(["When", "Who", "Did", "To", "Until", "Reason"], entries.map(m => [
    time(m.at),
    m.actorAccountId ? link("#/account/" + m.actorAccountId, m.actorName || short(m.actorAccountId)) : h("span", { class: "muted" }, "command on the machine"),
    m.action,
    link("#/account/" + m.targetAccountId, m.targetName || short(m.targetAccountId)),
    m.until ? time(m.until) : "",
    m.reason,
  ]), "Nothing.");
}

async function moderation(no, params) {
  const beforeId = params.get("beforeId");
  const list = await api("/moderation" + (beforeId ? "?beforeId=" + encodeURIComponent(beforeId) : ""));
  if (no !== routeNo) return;
  show(
    h("h1", {}, "Moderation log"),
    h("p", { class: "muted" }, "Roles, bans and mutes, newest first."),
    moderationTable(list.entries),
    list.next ? h("p", {}, link("#/moderation?beforeId=" + list.next, "Older →")) : null);
}

function ownerLink(owner, id, names) {
  if (!id) return owner;
  const name = names[id] || short(id);
  if (owner === "character" || owner === "stash") return link("#/items/" + owner + "/" + id, owner + ": " + name);
  if (owner === "world") return link("#/run/" + id, "world: " + name);
  return owner + " " + short(id);
}

function itemRows(items) {
  return items.map(i => [
    link("#/item/" + i.id, short(i.id)),
    i.definitionId,
    i.container ? i.container + " " + i.slot : (i.slot !== null ? "slot " + i.slot : "world"),
    num(i.quantity),
    num(i.durability),
    i.loadedRounds ? i.loadedRounds + " × " + i.loadedAmmoId : "",
    parts(i.parts),
    time(i.updatedAt),
  ]);
}

async function items(no, params, owner, id) {
  const d = await api("/items?owner=" + encodeURIComponent(owner) + "&id=" + encodeURIComponent(id));
  if (no !== routeNo) return;
  show(
    h("h1", {}, (owner === "world" ? "World of " : owner === "stash" ? "Stash of " : "Carried by ") + (d.ownerName || short(id))),
    h("p", { class: "muted" }, d.total + " item(s)" + (d.items.length < d.total ? ", the first " + d.items.length + " shown" : "")),
    table(["Item", "What", "Where", "Amount ", "Durability ", "Loaded", "Parts", "Changed"], itemRows(d.items), "Nothing."));
}

async function item(no, params, id) {
  const d = await api("/items/" + encodeURIComponent(id));
  if (no !== routeNo) return;
  const i = d.item;
  const owner = i ? (i.characterId ? ["character", i.characterId] : i.stashAccountId ? ["stash", i.stashAccountId] : ["world", i.worldRunId]) : null;
  show(
    h("h1", {}, "Item " + short(d.id)),
    h("p", { class: "muted mono" }, d.id),
    i ? h("div", {},
      h("p", {}, i.definitionId + " · now with ", ownerLink(owner[0], owner[1], d.names)),
      table(["What", "Where", "Amount ", "Durability ", "Loaded", "Parts", "Changed"], itemRows([i]).map(r => r.slice(1))))
      : h("p", { class: "warn" }, d.history.length ? "This item no longer exists (used up, merged or destroyed)." : "No item has ever had this id."),
    h("h2", {}, "History (item audit)"),
    table(["#", "When", "Why", "From", "To", "Amount ", "Durability ", "Loaded", "Parts", "Run / seq", "Other item"], d.history.map(e => [
      num(e.id),
      time(e.at),
      e.reason + (e.first ? " (first)" : ""),
      ownerLink(e.fromOwner, e.fromId, d.names),
      ownerLink(e.toOwner, e.toId, d.names),
      num(e.quantityBefore === e.quantityAfter ? e.quantityAfter : e.quantityBefore + " → " + e.quantityAfter),
      num(e.durabilityBefore === e.durabilityAfter ? e.durabilityAfter : e.durabilityBefore + " → " + e.durabilityAfter),
      e.loadedRoundsBefore === e.loadedRoundsAfter && e.loadedAmmoBefore === e.loadedAmmoAfter ? (e.loadedRoundsAfter ? String(e.loadedRoundsAfter) : "")
        : (e.loadedRoundsBefore + " → " + e.loadedRoundsAfter + " " + (e.loadedAmmoAfter || e.loadedAmmoBefore || "")),
      partsChange(e),
      e.runId ? h("span", {}, link("#/run/" + e.runId, short(e.runId)), e.journalSeq !== null ? " · " + e.journalSeq : "") : "menu",
      e.relatedId ? link("#/item/" + e.relatedId, short(e.relatedId)) : "",
    ]), "No history."),
    d.moreHistory ? h("p", { class: "note" }, "Only the first entries are shown.") : null);
}

/** What came to a character and what left it in a time span (ADR 041). */
async function itemChanges(no, params, id) {
  const to = params.get("to");
  const from = params.get("from");
  const beforeId = params.get("beforeId");
  const query = new URLSearchParams({ character: id });
  if (from) query.set("from", from);
  if (to) query.set("to", to);
  if (beforeId) query.set("beforeId", beforeId);
  const d = await api("/items/changes?" + query);
  if (no !== routeNo) return;
  const first = h("input", { type: "datetime-local", value: localTime(d.from), "aria-label": "From" });
  const last = h("input", { type: "datetime-local", value: localTime(d.to), "aria-label": "To" });
  const go = (a, b) => { location.hash = "#/changes/" + id + "?from=" + encodeURIComponent(a.toISOString()) + "&to=" + encodeURIComponent(b.toISOString()); };
  const back = hours => h("button", { type: "button", class: "quiet", onclick: () => go(new Date(Date.now() - hours * 3600000), new Date()) },
    hours < 24 ? "last " + hours + " h" : "last " + hours / 24 + " days");
  const older = new URLSearchParams({ from: d.from, to: d.to, beforeId: String(d.next) });
  show(
    h("h1", {}, "Item changes of " + (d.characterName || short(id))),
    h("p", { class: "muted" }, "What came to the character and what left it, newest first. At most 31 days at once. "
      + "Moves inside the backpack are not kept anywhere."),
    h("div", { class: "row" }, first, "to", last,
      h("button", { type: "button", onclick: () => { if (first.value && last.value) go(new Date(first.value), new Date(last.value)); } }, "Show"),
      back(1), back(6), back(48), back(168)),
    table(["When", "Item", "What", "Why", "From", "To", "Amount ", "Parts", "Run / seq"], d.changes.map(e => [
      time(e.at),
      link("#/item/" + e.itemId, short(e.itemId)),
      e.definitionId,
      e.reason,
      ownerLink(e.fromOwner, e.fromId, d.names),
      ownerLink(e.toOwner, e.toId, d.names),
      num(e.quantityBefore === e.quantityAfter ? e.quantityAfter : e.quantityBefore + " → " + e.quantityAfter),
      partsChange(e),
      e.runId ? h("span", {}, link("#/run/" + e.runId, short(e.runId)), e.journalSeq !== null ? " · " + e.journalSeq : "") : "menu",
    ]), "Nothing in this time."),
    d.next ? h("p", {}, link("#/changes/" + id + "?" + older, "Older →")) : null);
}

/** A time for a datetime-local field: the clock of this PC, to the minute above, so nothing falls out of the span. */
function localTime(value) {
  const date = new Date(Math.ceil(new Date(value).getTime() / 60000) * 60000);
  return new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
}

/** The parts on a weapon (ADR 034): ids with commas. */
function parts(text) {
  return text ? text.split(",").map(x => x.replace(/^attachment\./, "")).join(", ") : "";
}

function partsChange(e) {
  const before = parts(e.partsBefore);
  const after = parts(e.partsAfter);
  return before === after ? after : (before || "none") + " → " + (after || "none");
}

// ------------------------------------------------------------------ bug reports (ADR 041)
// Players write the text, and everything else comes from their browser: only ever shown as text.

async function reports(no, params) {
  const before = params.get("before");
  const beforeId = params.get("beforeId");
  const list = await api("/reports" + (before ? "?before=" + encodeURIComponent(before) + (beforeId ? "&beforeId=" + encodeURIComponent(beforeId) : "") : ""));
  if (no !== routeNo) return;
  show(
    h("h1", {}, "Bug reports"),
    h("p", { class: "muted" }, "Sent by players with F8, newest first. Pictures and logs go after 30 days, and up to 14 more in the backups; earlier when there are too many newer ones. The text goes after a year."),
    table(["When", "Text", "Player", "Map", "Pictures/s ", "Build", ""], list.reports.map(r => [
      h("span", { class: "nowrap" }, link("#/report/" + r.id, time(r.at))),
      h("span", { class: "words" }, r.text),
      link("#/account/" + r.accountId, r.characterName || r.accountName),
      r.mapId || "menu",
      num(r.framesPerSecond > 0 ? r.framesPerSecond.toFixed(0) : "–"),
      h("span", { class: "mono" }, r.build),
      h("span", { class: "nowrap" }, [r.hasPicture ? "picture" : null, r.hasLog ? "log" : null].filter(x => x).join(", ")),
    ]), "No report yet."),
    list.next ? h("p", {}, link("#/reports?before=" + encodeURIComponent(list.next) + "&beforeId=" + encodeURIComponent(list.nextId), "Older →")) : null);
}

async function report(no, params, id) {
  const d = await api("/reports/" + encodeURIComponent(id));
  if (no !== routeNo) return;
  const r = d.report;
  const place = h("div", {}, r.hasPicture ? h("p", { class: "muted" }, "Loading…") : h("p", { class: "muted" }, "None: left out by the player, older than 30 days, or let go because there were too many newer ones."));
  show(
    h("h1", {}, "Bug report"),
    h("p", { class: "muted" }, time(r.at) + " (" + ago(r.at) + ") · ", link("#/account/" + r.accountId, r.accountName),
      r.characterName ? " as " + r.characterName : ""),
    h("p", { class: "said" }, d.text),
    table(["Map", "Place", "Pictures/s ", "Build", "Content", "Device", "Run"], [[
      r.mapId || "menu",
      r.mapId ? d.x.toFixed(0) + ", " + d.y.toFixed(0) + ", " + d.z.toFixed(0) : "–",
      num(r.framesPerSecond > 0 ? r.framesPerSecond.toFixed(0) : "–"),
      h("span", { class: "mono" }, r.build),
      h("span", { class: "mono" }, d.content),
      d.device,
      d.runId ? link("#/run/" + d.runId, short(d.runId)) : "–"]]),
    r.characterId
      ? h("p", {}, link("#/changes/" + r.characterId + "?from=" + encodeURIComponent(new Date(new Date(r.at).getTime() - 3600000).toISOString())
        + "&to=" + encodeURIComponent(new Date(new Date(r.at).getTime() + 60000).toISOString()), "Item changes in the hour before"))
      : null,
    h("h2", {}, "Picture"),
    place,
    h("h2", {}, "Log"),
    d.log ? h("pre", { class: "mono" }, d.log) : h("p", { class: "muted" }, "None."));
  if (!r.hasPicture) return;
  try {
    const data = await picture("/reports/" + encodeURIComponent(id) + "/picture");
    if (no === routeNo) place.replaceChildren(h("img", { class: "picture", src: data, alt: "The player's screen" }));
  } catch (e) {
    if (no === routeNo) place.replaceChildren(errorBox(e.message || String(e)));
  }
}

/** A picture needs the key, so it cannot be a plain address. It becomes a data: address, always as a JPG whatever came. */
async function picture(path) {
  const response = await fetch(BASE + path, {
    headers: { Authorization: "Bearer " + sessionStorage.getItem(KEY) },
    cache: "no-store",
    credentials: "omit",
    referrerPolicy: "no-referrer",
  });
  if (!response.ok || response.headers.get("Content-Type") !== "image/jpeg") throw new Error("The picture could not be loaded.");
  const data = new Uint8Array(await response.arrayBuffer());
  let text = "";
  for (let i = 0; i < data.length; i += 8192) text += String.fromCharCode(...data.subarray(i, i + 8192));
  return "data:image/jpeg;base64," + btoa(text);
}

// ------------------------------------------------------------------ curves (ADR 036)

const SVG = "http://www.w3.org/2000/svg";
const PLOT = { width: 600, height: 100 }; // the svg's own units; the page stretches it
let openTables = new Set(); // the page is built anew every 30 s: what was unfolded stays so

function svg(tag, attrs) {
  const el = document.createElementNS(SVG, tag);
  for (const [name, value] of Object.entries(attrs)) el.setAttribute(name, String(value));
  return el;
}

/** The next round number: 1, 2, 2.5 or 5 times a power of ten. */
function roundUp(value) {
  if (!(value > 0)) return 1;
  const power = Math.pow(10, Math.floor(Math.log10(value)));
  return [1, 2, 2.5, 5, 10].map(x => x * power).find(x => x >= value * 0.999);
}

function clock(date) {
  return date.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" });
}

/** A line per series with a gap where nothing came. A single point becomes a dot, because the line's ends are round. */
function linePath(values, max) {
  let path = "";
  let pen = false;
  values.forEach((v, i) => {
    if (v === null) { pen = false; return; }
    const x = (i / (values.length - 1) * PLOT.width).toFixed(1);
    const y = (PLOT.height - v / max * PLOT.height).toFixed(1);
    path += (pen ? "L" : "M") + x + " " + y + (pen ? "" : "h0");
    pen = true;
  });
  return path;
}

/**
 * One small chart of a day. series: [{ name, values }] (one or two, the same unit); limit: { name, value } or nothing.
 * Pointing at it, or the arrow keys, show time and value in its head.
 */
function chart(title, unit, day, series, limit) {
  const count = series[0].values.length;
  const highest = Math.max(0, ...series.flatMap(s => s.values.filter(v => v !== null)));
  const max = roundUp(Math.max(highest, limit ? limit.value * 1.1 : 0));
  const say = v => v === null ? "–" : v.toLocaleString() + (unit ? " " + unit : "");
  const at = i => new Date(new Date(day.from).getTime() + i * day.pointSeconds * 1000);
  const last = Math.max(...series.map(s => s.values.findLastIndex(v => v !== null)));

  const readout = h("span", { class: "readout" });
  const plot = svg("svg", { viewBox: "0 0 " + PLOT.width + " " + PLOT.height, preserveAspectRatio: "none", class: "plot", tabindex: "0",
    role: "img", "aria-label": title + ", the last 24 hours. The table below has the numbers." });
  for (const y of [0, 0.5, 1]) plot.append(svg("line", { x1: 0, x2: PLOT.width, y1: y * PLOT.height, y2: y * PLOT.height, class: "grid" }));
  if (limit) {
    const y = PLOT.height - limit.value / max * PLOT.height;
    plot.append(svg("line", { x1: 0, x2: PLOT.width, y1: y, y2: y, class: "limit" }));
  }
  series.forEach((s, n) => plot.append(svg("path", { d: linePath(s.values, max), class: "series s" + (n + 1) })));
  const cross = svg("line", { x1: 0, x2: 0, y1: 0, y2: PLOT.height, class: "cross", visibility: "hidden" });
  plot.append(cross);

  let shown = -1;
  const pointAt = i => {
    shown = i;
    cross.setAttribute("visibility", i < 0 ? "hidden" : "visible");
    const here = i < 0 ? last : i;
    if (i >= 0) {
      const x = i / (count - 1) * PLOT.width;
      cross.setAttribute("x1", x);
      cross.setAttribute("x2", x);
    }
    readout.textContent = here < 0 ? "no numbers yet"
      : (i < 0 ? "" : clock(at(here)) + "  ") + series.map(s => (series.length > 1 ? s.name + " " : "") + say(s.values[here])).join(" · ");
  };
  plot.addEventListener("pointermove", e => {
    const box = plot.getBoundingClientRect();
    pointAt(Math.max(0, Math.min(count - 1, Math.round((e.clientX - box.left) / box.width * (count - 1)))));
  });
  plot.addEventListener("pointerleave", () => pointAt(-1));
  plot.addEventListener("blur", () => pointAt(-1));
  plot.addEventListener("keydown", e => {
    const step = e.key === "ArrowLeft" ? -1 : e.key === "ArrowRight" ? 1 : 0;
    if (!step) return;
    e.preventDefault();
    pointAt(Math.max(0, Math.min(count - 1, (shown < 0 ? last : shown) + step * (e.shiftKey ? 30 : 1))));
  });
  pointAt(-1);

  return h("figure", { class: "chart" },
    h("figcaption", {}, h("span", { class: "title" }, title), readout),
    h("div", { class: "legend" },
      series.length > 1 ? series.map((s, n) => h("span", {}, h("i", { class: "key s" + (n + 1) }), s.name)) : null,
      limit ? h("span", {}, h("i", { class: "key limit" }), limit.name + ": " + say(limit.value)) : null),
    h("div", { class: "plotrow" },
      h("div", { class: "axis" }, h("span", {}, max.toLocaleString()), h("span", {}, "0")),
      plot),
    h("div", { class: "times" }, h("span", {}, clock(at(0))), h("span", {}, clock(at(Math.round(count / 2)))), h("span", {}, "now")));
}

/** The worst of every hour as a table: the same numbers without pointing at anything. */
function hourTable(day) {
  const c = day.curves;
  const perHour = 3600 / day.pointSeconds;
  const rows = [];
  for (let i = c.players.length - perHour; i >= 0; i -= perHour) {
    const worst = (values, pick) => {
      const some = values.slice(i, i + perHour).filter(v => v !== null);
      return num(some.length ? pick(...some).toLocaleString() : "–");
    };
    if (c.players.slice(i, i + perHour).every(v => v === null)) continue;
    const from = new Date(new Date(day.from).getTime() + i * day.pointSeconds * 1000);
    rows.push([h("span", { class: "nowrap" }, clock(from)), worst(c.players, Math.max), worst(c.zombies, Math.max), worst(c.ticksPerSecond, Math.min),
      worst(c.tickP99Ms, Math.max), worst(c.tickMaxMs, Math.max), worst(c.kilobytesOut, Math.max), worst(c.kilobytesIn, Math.max),
      worst(c.memoryMb, Math.max), worst(c.journalWaiting, Math.max)]);
  }
  const details = h("details", { open: openTables.has(day.serverId) ? "" : null },
    h("summary", {}, "The same as a table, by the hour"),
    table(["Hour from", "Players ", "Zombies ", "Ticks/s (lowest) ", "Tick p99 ms ", "Longest tick ms ", "KB/s out ", "KB/s in ", "Memory MB ",
      "Saves waiting "], rows, "No numbers yet."));
  details.addEventListener("toggle", () => details.open ? openTables.add(day.serverId) : openTables.delete(day.serverId));
  return details;
}

function serverDays(v) {
  const days = v.servers || [];
  return [
    h("h2", {}, "Game servers, the last 24 hours"),
    !days.length ? h("p", { class: "muted" }, "No game server has sent its numbers since this API started. An older server build never does: "
      + "its newest stats line is in the table \"Game servers\".") : null,
    days.map(d => {
      const c = d.curves;
      const silent = (new Date(v.serverTime) - new Date(d.at)) / 1000 > 60;
      return h("section", {},
        h("p", {}, h("strong", {}, "Server " + d.serverId), " · ",
          h("span", { class: silent ? "warn" : "ok" }, silent ? "no numbers for " + span(Math.round((new Date(v.serverTime) - new Date(d.at)) / 1000)) : "sends its numbers"),
          " · " + d.players + (d.places ? " of " + d.places : "") + " players"),
        h("div", { class: "charts" },
          chart("Players", "", d, [{ name: "players", values: c.players }], d.places ? { name: "places", value: d.places } : null),
          chart("Zombies alive", "", d, [{ name: "zombies", values: c.zombies }]),
          chart("Ticks a second", "", d, [{ name: "ticks", values: c.ticksPerSecond }], { name: "warning below", value: v.limits.minTicksPerSecond }),
          chart("Work per tick, 99 of 100 are below", "ms", d, [{ name: "p99", values: c.tickP99Ms }], { name: "time there is", value: 33 }),
          chart("Longest tick", "ms", d, [{ name: "longest", values: c.tickMaxMs }]),
          chart("Traffic", "KB/s", d, [{ name: "to players", values: c.kilobytesOut }, { name: "from players", values: c.kilobytesIn }]),
          chart("Memory", "MB", d, [{ name: "memory", values: c.memoryMb }]),
          chart("Saves waiting for the API", "", d, [{ name: "waiting", values: c.journalWaiting }])),
        hourTable(d));
    }),
    days.length ? h("p", { class: "note" }, "A point is two minutes and shows the worst moment in them (traffic: the mean). Kept in the API's memory: "
      + "the curves start again when the API does.") : null,
  ];
}

function answerTimes(v) {
  const some = t => t.answers > 0;
  const cells = t => [num(t.answers.toLocaleString()), num(some(t) ? fixed(t.p50Ms, 1) : "–"), num(some(t) ? fixed(t.p99Ms, 1) : "–"),
    num(some(t) ? fixed(t.maxMs, 1) : "–"), num(t.failed ? h("span", { class: "bad" }, t.failed) : "0")];
  return [
    h("h2", {}, "How long the API's answers take"),
    table(["Route", "Last hour ", "p50 ms ", "p99 ms ", "Slowest ", "Failed ", "24 hours ", "p50 ms ", "p99 ms ", "Slowest ", "Failed "],
      (v.routes || []).map(r => [h("span", { class: "mono" }, r.route), ...cells(r.hour), ...cells(r.day)]), "Nobody asked for anything yet."),
    h("p", { class: "note" }, "p50: half of the answers were faster. p99: 99 of 100 were. Failed: the API answered with an error of its own (500 or higher), or the caller gave up after a long wait. "
      + "\"Last hour\" is this clock hour and the one before."),
  ];
}

async function server(no) {
  const v = await api("/host");
  if (no !== routeNo) return;
  const now = v.serverTime;
  const head = [
    h("h1", {}, "Server"),
    h("p", { class: "muted" }, "The machine's own facts, written once a minute by ops-snapshot.sh, and what the API remembers · refreshes every 30 s"),
    h("h2", {}, "Needs a look"),
    alertList(v.alerts),
  ];
  const s = v.host;
  if (!v.configured || !s) {
    show(head, h("p", { class: "note" }, v.configured
      ? (v.hostProblem || "No snapshot.") + " Install the cron job: infra/README.md 2.4."
      : "Not set up: Ops:HostDir is empty (infra/README.md 2.4)."), serverDays(v), answerTimes(v), restoreBlock(v, now));
    refreshTimer = setTimeout(() => run(no, server), 30000);
    return;
  }

  const limits = v.limits;
  const memory = s.memory && s.memory.totalBytes > 0 ? s.memory : null;
  const memFree = memory ? percent(memory.availableBytes, memory.totalBytes) : null;
  const disks = s.disks.map(d => {
    const free = percent(d.freeBytes, d.totalBytes);
    const cls = free < limits.diskFreeMinPercent ? "bad" : free < limits.diskFreeMinPercent + 10 ? "warn" : "ok";
    return [h("span", { class: "mono" }, d.path), num(bytes(d.totalBytes)), num(bytes(d.freeBytes)), num(h("span", { class: cls }, free + " %"))];
  });
  const containers = s.containers.map(c => [
    c.service,
    h("span", { class: c.state === "running" ? "ok" : (c.service === "bots" ? "muted" : "bad") }, c.state),
    h("span", { class: c.health === "unhealthy" ? "bad" : c.health === "healthy" ? "ok" : "muted" }, c.health || "–"),
    h("span", { class: "muted" }, c.status || ""),
  ]);
  const games = s.gameServers.map(g => [
    g.service,
    g.at ? h("span", { title: time(g.at) }, ago(g.at, now)) : h("span", { class: "bad" }, "none"),
    num(g.players ?? "–"), num(g.clients ?? "–"), num(g.dummies ?? "–"), num(g.objects ?? "–"),
    num(h("span", { class: g.ticksPerS !== null && g.ticksPerS < limits.minTicksPerSecond ? "bad" : "" }, fixed(g.ticksPerS, 1))),
    num(fixed(g.tickP50Ms, 1) + " / " + fixed(g.tickP99Ms, 1) + " / " + fixed(g.tickMaxMs, 1)),
    num(g.inBps === null ? "–" : bytes(g.inBps) + "/s"), num(g.outBps === null ? "–" : bytes(g.outBps) + "/s"),
    num(fixed(g.monoUsedMB, 0) + " / " + fixed(g.unityReservedMB, 0)),
    g.problem ? h("span", { class: "warn" }, g.problem) : "",
  ]);
  const r = s.releases;
  const shown = s.backups.slice(0, 15);
  show(
    head,
    h("h2", {}, "Machine"),
    h("div", { class: "cards" },
      card("snapshot written", ago(s.writtenAt, now)),
      card("up for", span(s.uptimeSeconds)),
      card("load (1/5/15 min), " + s.cpus + " CPUs", s.load.map(x => x.toFixed(2)).join(" / ")),
      memory
        ? card("memory free of " + bytes(memory.totalBytes), memFree + " %", memFree < limits.memoryFreeMinPercent ? "alert" : "")
        : card("memory free", "–")),
    h("h2", {}, "Disks"),
    table(["Disk", "Size ", "Free ", "Free % "], disks, "No disk in the snapshot."),
    h("h2", {}, "Containers"),
    table(["Service", "State", "Health", "Status"], containers, "No container in the snapshot."),
    h("h2", {}, "Game servers"),
    table(["Service", "Stats line", "Players ", "Clients ", "Dummies ", "Objects ", "Ticks/s ", "Tick ms p50/p99/max ",
      "In ", "Out ", "MB mono/reserved ", "Note"], games, "No game server is running."),
    h("p", { class: "note" }, "From the newest stats line of each container. A healthy server runs 30 ticks a second."),
    serverDays(v),
    answerTimes(v),
    h("h2", {}, "Game-server releases"),
    r ? h("p", {}, "Current ", h("span", { class: "mono" }, r.current || "–"), " · previous (rollback) ",
      h("span", { class: "mono" }, r.previous || "–"), " · on disk: " + (r.all || []).length)
      : h("p", { class: "muted" }, "No release folder."),
    h("h2", {}, "Backups"),
    table(["File", "Size ", "Written", "Age "], shown.map(b => [h("span", { class: "mono" }, b.name), num(bytes(b.bytes)),
      time(b.at), num(ago(b.at, now))]), "No backup."),
    s.backups.length > shown.length ? h("p", { class: "note" }, (s.backups.length - shown.length) + " older ones not shown.") : null,
    restoreBlock(v, now),
    s.errors.length ? [h("h2", {}, "The script could not read"), h("ul", {}, s.errors.map(e => h("li", {}, e)))] : null,
  );
  refreshTimer = setTimeout(() => run(no, server), 30000);
}

function restoreBlock(v, now) {
  const t = v.restoreTest;
  return [
    h("h2", {}, "Restore test"),
    !t ? h("p", { class: "muted" }, v.restoreProblem || "None yet.")
      : [
        h("p", {},
          t.ok ? h("span", { class: "badge ok" }, "worked") : h("span", { class: "badge bad" }, "failed"),
          " " + time(t.finishedAt) + " (" + ago(t.finishedAt, now) + ") · ",
          h("span", { class: "mono" }, t.backup || "–"),
          " · " + t.tables + " tables · last migration ", h("span", { class: "mono" }, t.lastMigration || "–")),
        t.message ? h("pre", {}, t.message) : null,
      ],
  ];
}

async function content(no) {
  const list = await api("/api/content/versions");
  if (no !== routeNo) return;
  show(
    h("h1", {}, "Content versions"),
    h("p", { class: "muted" }, "Published with the Weapon Creator (ADR 005, 012). Newest first."),
    table(["Version", "Published", "By", "Notes"], (list.versions || []).map(v => [
      num("#" + v.id), time(v.publishedAt), v.publishedBy, v.notes || "",
    ]), "No content version published yet."));
}

// ------------------------------------------------------------------ routing

const routes = [
  [/^$/, overview],
  [/^server$/, server],
  [/^runs$/, runs],
  [/^run\/([0-9a-f-]{36})$/i, runDetail],
  [/^refusals$/, refusals],
  [/^refusal\/(\d+)$/, refusalDetail],
  [/^players$/, players],
  [/^account\/([0-9a-f-]{36})$/i, account],
  [/^items\/(character|stash|world)\/([0-9a-f-]{36})$/i, items],
  [/^item\/([0-9a-f-]{36})$/i, item],
  [/^changes\/([0-9a-f-]{36})$/i, itemChanges],
  [/^reports$/, reports],
  [/^report\/([0-9a-f-]{36})$/i, report],
  [/^moderation$/, moderation],
  [/^content$/, content],
];

async function run(no, fn, ...args) {
  try {
    await fn(no, ...args);
  } catch (e) {
    if (no !== routeNo) return;
    if (e instanceof KeyError) {
      keyScreen(e.message === "No key yet." ? null : e.message);
      return;
    }
    show(errorBox(e.message || String(e)));
    // The overview and the server page keep trying, so they come back by themselves once the API answers again.
    if (fn === overview || fn === server) refreshTimer = setTimeout(() => run(no, fn), fn === overview ? 10000 : 30000);
  }
}

function route() {
  clearTimeout(refreshTimer);
  const no = ++routeNo;
  const hash = location.hash.replace(/^#\/?/, "");
  const [path, query] = hash.split("?");
  const params = new URLSearchParams(query || "");
  for (const a of document.querySelectorAll("#nav a")) {
    const target = a.getAttribute("href").slice(2);
    a.classList.toggle("on", target === path || (target && path.startsWith(target.replace(/s$/, ""))));
  }
  if (!sessionStorage.getItem(KEY)) {
    keyScreen();
    return;
  }
  forget.hidden = false;
  for (const [pattern, fn] of routes) {
    const match = pattern.exec(path);
    if (match) {
      show(h("p", { class: "muted" }, "Loading…"));
      run(no, fn, params, ...match.slice(1));
      return;
    }
  }
  show(errorBox("No such page."), h("p", {}, link("#/", "Back to the overview")));
}

window.addEventListener("hashchange", route);
// A click on the link of the page that is open loads it again (no hashchange then).
document.getElementById("nav").addEventListener("click", e => {
  if (e.target instanceof HTMLAnchorElement && e.target.getAttribute("href") === location.hash) route();
});
route();
