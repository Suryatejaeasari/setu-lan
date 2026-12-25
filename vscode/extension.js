"use strict";
const vscode = require("vscode"), path = require("path"), crypto = require("crypto");
const ot = require("./ot"), { Link } = require("./link"), { HostShare, GuestShare, MAX_SHARE } = require("./share");
const { window, workspace, commands, Uri } = vscode;
const VERSION = require("./package.json").version;
const MAX_TEXT = 2000;
const COLORS = ["#E0A33E", "#43C06B", "#3B82C4", "#C678DD", "#E06C75", "#2BBAC5", "#D19A66", "#98C379"];

let link, state = { chats: [], people: [] }, connected = false, view = null, bar, chatKey = null, lines = [];
const shares = new Map();    // sid -> { share, uri, cursors }
const invites = new Map();   // sid -> { key, name, mode }

const clean = s => String(s ?? "").replace(/[\u0000-\u001f\u007f]/g, " ");
const lf = s => s.replace(/\r\n?/g, "\n");
const chat = key => (state.chats || []).find(c => c.key === key);
const nameOf = key => chat(key)?.name || (state.people || []).find(p => p.key === key)?.name || key;
const say = (key, m) => link.send({ t: "code", key, data: JSON.stringify(m) });

// ---------------- editor <-> share ----------------
// Works in characters with \n line ends, whatever the file itself uses.
class DocEd {
  constructor(doc) { this.uri = doc.uri; }
  get doc() { return workspace.textDocuments.find(d => d.uri.toString() === this.uri.toString()); }
  text() { const d = this.doc; if (!d) throw new Error("closed"); return lf(d.getText()); }
  apply(places) {
    const d = this.doc;
    if (!d) return Promise.resolve(false);
    const range = p => new vscode.Range(p.l, p.c, p.l2, p.c2);
    // A visible editor refuses the edit if the user typed in between; the other way does not always.
    const e = window.visibleTextEditors.find(e => e.document === d);
    if (e) return Promise.resolve(e.edit(b => { for (const p of places) b.replace(range(p), p.text); }, { undoStopBefore: false, undoStopAfter: false }));
    const edit = new vscode.WorkspaceEdit();
    for (const p of places) edit.replace(this.uri, range(p), p.text);
    return Promise.resolve(workspace.applyEdit(edit));
  }
}
const toOffset = (text, p) => { let at = 0; for (let l = 0; l < p.line; l++) { const i = text.indexOf("\n", at); if (i < 0) break; at = i + 1; } return Math.min(at + p.character, text.length); };
function toPosition(text, o) { o = Math.min(o, text.length); const b = text.slice(0, o); const i = b.lastIndexOf("\n"); return new vscode.Position(b.split("\n").length - 1, o - i - 1); }

// Files of others: in memory only, never on this PC's disk unless the user saves a copy.
class SharedFiles {
  constructor() { this.files = new Map(); this.ev = new vscode.EventEmitter(); this.onDidChangeFile = this.ev.event; }
  get(uri) { const f = this.files.get(uri.path); if (!f) throw vscode.FileSystemError.FileNotFound(uri); return f; }
  watch() { return new vscode.Disposable(() => { }); }
  stat(uri) { const f = this.get(uri); return { type: vscode.FileType.File, ctime: 0, mtime: f.m, size: f.b.length }; }
  readFile(uri) { return this.get(uri).b; }
  writeFile(uri, b) { const f = this.get(uri); f.b = b; f.m = Date.now(); }
  readDirectory() { return []; }
  createDirectory(u) { throw vscode.FileSystemError.NoPermissions(u); }
  delete(u) { throw vscode.FileSystemError.NoPermissions(u); }
  rename(u) { throw vscode.FileSystemError.NoPermissions(u); }
}
const files = new SharedFiles();
const viewText = new Map(), viewEv = new vscode.EventEmitter();
const shareOf = uri => uri && [...shares.values()].find(s => s.uri?.toString() === uri.toString() && !s.share.over);

// ---------------- cursors of the others ----------------
const kinds = new Map(), colors = new Map();
// low: on the first line there is no room above, so the name goes below
function kindFor(id, name, low) {
  const k = id + "\n" + name + (low ? "\n" : "");
  if (!kinds.has(k)) {
    if (!colors.has(id)) colors.set(id, COLORS[colors.size % COLORS.length]);      // everyone gets another one
    const color = colors.get(id);
    kinds.set(k, {
      caret: window.createTextEditorDecorationType({
        borderStyle: "solid", borderColor: color, borderWidth: "0 0 0 2px", rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed,
        after: { contentText: name, color: "#fff", backgroundColor: color, margin: "0", textDecoration: `none; position: absolute; transform: translateY(${low ? 85 : -85}%); font-size: 10px; line-height: 14px; padding: 0 4px; border-radius: 3px; white-space: nowrap; pointer-events: none; z-index: 5` }
      }),
      range: window.createTextEditorDecorationType({ backgroundColor: color + "44" })
    });
  }
  return kinds.get(k);
}
function showCursor(s, id, name, c) {
  const old = s.cursors.get(id); clearTimeout(old?.timer);
  if (!c) { if (old) { s.cursors.delete(id); draw(s, old.name, id, null); } return; }
  s.cursors.set(id, { name: clean(name), c });
  draw(s, clean(name), id, c);
}
function draw(s, name, id, c) {
  const up = kindFor(id, name, false), low = kindFor(id, name, true);
  for (const e of window.visibleTextEditors) {
    if (e.document.uri.toString() !== s.uri?.toString()) continue;
    if (!c) { for (const k of [up, low]) { e.setDecorations(k.caret, []); e.setDecorations(k.range, []); } continue; }
    const t = lf(e.document.getText()), a = toPosition(t, c.a), h = toPosition(t, c.h);
    e.setDecorations(up.caret, h.line ? [new vscode.Range(h, h)] : []);
    e.setDecorations(low.caret, h.line ? [] : [new vscode.Range(h, h)]);
    e.setDecorations(up.range, a.isEqual(h) ? [] : [new vscode.Range(a, h)]);
  }
}

// ---------------- sharing ----------------
function started(s) { shares.set(s.share.sid, s); refresh(); }
function changed(s) {
  if (s.share.over && !s.done) {
    s.done = true;
    for (const id of [...s.cursors.keys()]) showCursor(s, id, "", null);
    const why = s.share.why;
    if (s.share.host) { if (why) window.showInformationMessage(`Setu: ${s.share.name} is no longer shared. ${clean(why)}`); }
    else if (s.uri && !s.closed) window.showInformationMessage(`Setu: ${s.share.name} is no longer shared. ${clean(why || "")}`, "Save a copy").then(b => b && saveCopy(s));
    shares.delete(s.share.sid);
  }
  refresh();
}
async function saveCopy(s) {
  const folder = workspace.workspaceFolders?.[0]?.uri;
  const to = await window.showSaveDialog({ defaultUri: folder ? Uri.joinPath(folder, s.share.name) : Uri.file(path.join(require("os").homedir(), s.share.name)) });
  if (!to) return;
  await workspace.fs.writeFile(to, Buffer.from(s.share.text ?? "", "utf8"));
  window.showTextDocument(to);
}
const targets = () => (state.chats || []).filter(c => c.share);

async function shareFile(keys, mode) {
  const e = window.activeTextEditor;
  if (!connected) return void window.showWarningMessage("Setu is not connected.");
  if (!e || e.document.uri.scheme.startsWith("setu")) return void window.showInformationMessage("Setu: open the file you want to share first.");
  const doc = e.document, there = shareOf(doc.uri);
  if (doc.getText().length > MAX_SHARE) return void window.showWarningMessage("Setu: this file is too large to share (100,000 characters at most).");
  const free = targets().filter(c => !there || !["in", "invited"].includes(there.share.guests.get(c.key)?.state));
  if (!free.length) return void window.showInformationMessage(there ? "Setu: everyone you can share with already has it." : "Setu: start a chat with someone first. You can share with people you are chatting with.");
  const name = path.basename(doc.fileName) || "untitled";
  if (!Array.isArray(keys)) {
    const pick = await window.showQuickPick(free.map(c => ({ label: c.name, description: c.name === c.sub ? "" : c.sub, key: c.key })), { canPickMany: true, title: `Share ${name} live`, placeHolder: "With whom?" });
    if (!pick?.length) return;
    keys = pick.map(p => p.key);
  }
  if (!there && !mode) {
    const m = await window.showQuickPick([{ label: "They can edit", mode: "edit", detail: "Everyone types in your file at the same time." }, { label: "They can only view", mode: "view", detail: "They follow what you type." }], { title: `Share ${name} live` });
    if (!m) return;
    mode = m.mode;
  }
  let s = there;
  if (!s) {
    if (doc.isClosed) return;
    s = { uri: doc.uri, cursors: new Map() };
    s.share = new HostShare({
      sid: crypto.randomBytes(12).toString("hex"), name, lang: doc.languageId, mode, me: () => state.me || "", ed: new DocEd(doc),
      send: say, change: () => changed(s), onCursor: (id, n, c) => showCursor(s, id, n, c)
    });
    started(s);
  }
  for (const k of keys) s.share.invite(k, nameOf(k));
  return s.share.sid;
}

function join(sid) {
  const i = invites.get(sid);
  if (!i) return;
  invites.delete(sid);
  const s = { cursors: new Map() };
  const base = path.basename(i.name.replace(/[\\/:*?"<>|]/g, "_")).slice(0, 80) || "shared";
  s.share = new GuestShare({
    sid, key: i.key, name: base, mode: i.mode, send: say, change: () => changed(s),
    onCursor: (id, n, c) => showCursor(s, id, n, c),
    open: async (text, share) => {
      try {
        const who = nameOf(i.key).replace(/[\\/:*?"<>|]/g, "_").slice(0, 40).trim() || "someone";
        let p = `/from ${who}/${base}`;                     // shown on the tab
        for (let n = 2; files.files.has(p) || viewText.has(p) || workspace.textDocuments.some(d => d.uri.scheme.startsWith("setu") && d.uri.path === p); n++) p = `/from ${who} (${n})/${base}`;
        if (i.mode === "edit") { files.files.set(p, { b: Buffer.from(text, "utf8"), m: Date.now() }); s.uri = Uri.from({ scheme: "setu", path: p }); }
        else { viewText.set(p, text); s.uri = Uri.from({ scheme: "setu-view", path: p }); }
        let doc = await workspace.openTextDocument(s.uri);
        if (share.lang && doc.languageId === "plaintext" && share.lang !== "plaintext" && (await vscode.languages.getLanguages()).includes(share.lang)) doc = await vscode.languages.setTextDocumentLanguage(doc, share.lang);
        await window.showTextDocument(doc, { preview: false });
        return i.mode === "edit" ? new DocEd(doc) : null;
      } catch (e) { console.error("setu", e); return null; }
    },
    setText: text => { viewText.set(s.uri.path, text); viewEv.fire(s.uri); }
  });
  started(s);
  s.share.join();
}
function decline(sid) { const i = invites.get(sid); if (i) { invites.delete(sid); say(i.key, { s: sid, k: "decline" }); refresh(); } }

function onCode(key, data) {
  let m; try { m = JSON.parse(data); } catch { return; }
  if (!m || typeof m.s !== "string" || typeof m.k !== "string") return;
  const s = shares.get(m.s);
  if (s) { if (s.share.host) s.share.got(key, m); else if (s.share.key === key) s.share.got(m); return; }
  if (m.k === "end" && invites.get(m.s)?.key === key) { invites.delete(m.s); refresh(); return; }
  if (m.k !== "invite" || !/^[0-9a-f]{24}$/.test(m.s) || invites.size >= 20) return;
  const i = { key, name: clean(m.name).slice(0, 80) || "a file", mode: m.mode === "edit" ? "edit" : "view" };
  invites.set(m.s, i);
  refresh();
  if (window.state.focused && !state.busy)
    window.showInformationMessage(`${nameOf(key)} wants to share ${i.name} with you (you can ${i.mode === "edit" ? "edit" : "only view"}).`, "Join", "Decline")
      .then(b => b === "Join" ? join(m.s) : b === "Decline" && decline(m.s));
}

// ---------------- messages from Setu ----------------
function got(m) {
  switch (m.t) {
    case "state": {
      const was = connected; state = m; connected = !!m.on;
      if (connected && !was) for (const s of shares.values()) if (!s.share.host) s.share.resume();
      for (const s of [...shares.values()]) {      // the chat is the permission to share
        const ok = k => k.startsWith("#") || !!chat(k) && (chat(k).state === "open");
        if (s.share.host) { for (const g of s.share.guests.values()) if (g.state !== "out" && !ok(g.key)) { g.state = "out"; g.why = "chat ended"; showCursor(s, g.key, "", null); } }
        else if (!ok(s.share.key)) s.share.end("The chat has ended.", true);
      }
      for (const [sid, i] of invites) if (!i.key.startsWith("#") && chat(i.key)?.state !== "open") invites.delete(sid);
      if (chatKey && !chat(chatKey)) { chatKey = null; lines = []; tellView(); }
      break;
    }
    case "log": if (m.key === chatKey) { lines = m.lines || []; view?.webview.postMessage({ t: "log", key: chatKey, lines }); } return;
    case "line": if (m.key === chatKey) { lines.push(...m.lines); if (lines.length > 500) lines.splice(0, lines.length - 500); view?.webview.postMessage({ t: "line", key: chatKey, lines: m.lines }); } return;
    case "code": onCode(m.key, m.data); return;
    case "taken": invites.delete(m.text); break;
    case "refused":
      for (const s of shares.values()) if (s.share.host) { const g = s.share.guests.get(m.key); if (g && g.state === "invited") { g.why = clean(m.text); } }
      break;
  }
  refresh();
}
function onLink(up) {
  if (!up) { connected = false; state = { chats: [], people: [] }; invites.clear(); lines = []; }
  else tellView();
  refresh();
}
// Setu shows no notification for a chat that you are reading here.
function tellView() { link?.send({ t: "view", key: chatKey, on: !!view?.visible && window.state.focused }); }

function refresh() {
  const n = (state.chats || []).reduce((a, c) => a + (c.new || 0), 0) + invites.size;
  bar.text = !link?.up ? "$(comment-discussion) Setu: not running" : `$(comment-discussion) Setu${n ? " " + n : ""}${state.busy ? "  $(circle-slash) Busy" : ""}`;
  bar.tooltip = !link?.up ? "Start the Setu app on this PC" : connected ? "Open Setu" : "Setu is not connected to the console";
  if (view) view.badge = { value: n, tooltip: n ? `${n} new` : "" };     // 0 hides it, undefined does not
  commands.executeCommand("setContext", "setu.connected", connected);
  context();
  view?.webview.postMessage({
    t: "state", up: !!link?.up, state, chatKey, old: !!state.ver && state.ver !== VERSION,
    invites: [...invites].map(([sid, i]) => ({ sid, who: nameOf(i.key), name: i.name, mode: i.mode })),
    shares: [...shares.values()].map(({ share: s }) => ({
      sid: s.sid, host: s.host, name: s.name, mode: s.mode, who: s.host ? "" : nameOf(s.key), waiting: !s.host && s.rev < 0,
      people: s.host ? [...s.guests.values()].map(g => ({ name: g.name, state: g.state, why: g.why || "" })) : []
    }))
  });
}
const context = () => commands.executeCommand("setContext", "setu.shared", !!shareOf(window.activeTextEditor?.document.uri));

// ---------------- panel ----------------
class Panel {
  constructor(root) { this.root = root; }
  resolveWebviewView(v) {
    view = v;
    const media = Uri.joinPath(this.root, "media"), at = f => v.webview.asWebviewUri(Uri.joinPath(media, f)), nonce = crypto.randomBytes(16).toString("hex");
    v.webview.options = { enableScripts: true, localResourceRoots: [media] };
    v.webview.html = `<!DOCTYPE html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src ${v.webview.cspSource}; script-src 'nonce-${nonce}'"><link rel="stylesheet" href="${at("panel.css")}"></head><body><div id="app"></div><script nonce="${nonce}" src="${at("panel.js")}"></script></body></html>`;
    v.webview.onDidReceiveMessage(m => {
      if (m.t === "ready") { refresh(); v.webview.postMessage({ t: "log", key: chatKey, lines }); }
      else if (m.t === "chat") { chatKey = m.key || null; lines = []; tellView(); refresh(); }
      else if (m.t === "send") send(m.key, m.text);
      else if (m.t === "join") join(m.sid);
      else if (m.t === "nojoin") decline(m.sid);
      else if (m.t === "stop") shares.get(m.sid)?.share.end();
      else if (m.t === "share") shareFile();
      else if (m.t === "report") report(m.key);
      else if (["ask", "accept", "decline", "end", "remove", "block", "unblock", "busy"].includes(m.t)) link.send({ t: m.t, key: m.key });
    });
    v.onDidChangeVisibility(tellView);
    v.onDidDispose(() => { view = null; tellView(); });
    tellView();
  }
}
async function report(key) {
  const to = nameOf("#host");
  const b = await window.showWarningMessage(`Report this chat with ${nameOf(key)}?`, { modal: true, detail: `The last 30 messages are sent to ${to}. ${nameOf(key)} is not told.` }, "Report");
  if (b) link.send({ t: "report", key });
}
function send(key, text) {
  text = lf(String(text)).trim();
  if (!text) return false;
  if (text.length > MAX_TEXT) { window.showWarningMessage(`Setu: a message can have ${MAX_TEXT} characters, this has ${text.length}. Share the file instead.`); return false; }
  link.send({ t: "send", key, text });
  return true;
}
async function sendSelection() {
  const e = window.activeTextEditor, text = e?.document.getText(e.selection);
  if (!text) return void window.showInformationMessage("Setu: select some code first.");
  const to = await window.showQuickPick((state.chats || []).filter(c => c.can).map(c => ({ label: c.name, description: c.name === c.sub ? "" : c.sub, key: c.key })), { title: "Send the selected code to" });
  if (to && send(to.key, text)) window.setStatusBarMessage(`Sent to ${to.label}`, 3000);
}

function activate(ctx) {
  bar = window.createStatusBarItem(vscode.StatusBarAlignment.Right, 50);
  bar.command = "setu.open"; bar.show();
  const throttle = (ms, f) => { let t, again; return () => { if (t) { again = true; return; } f(); t = setTimeout(() => { t = undefined; if (again) { again = false; f(); } }, ms); }; };
  const cursor = throttle(150, () => {
    const e = window.activeTextEditor, s = shareOf(e?.document.uri);
    if (!s) return;
    const t = lf(e.document.getText());
    s.share.cursor(toOffset(t, e.selection.anchor), toOffset(t, e.selection.active));
  });
  ctx.subscriptions.push(bar,
    workspace.registerFileSystemProvider("setu", files, { isCaseSensitive: true }),
    workspace.registerTextDocumentContentProvider("setu-view", { onDidChange: viewEv.event, provideTextDocumentContent: u => viewText.get(u.path) ?? "" }),
    window.registerWebviewViewProvider("setu.panel", new Panel(ctx.extensionUri)),
    commands.registerCommand("setu.open", () => commands.executeCommand("setu.panel.focus")),
    commands.registerCommand("setu.shareFile", (keys, mode) => shareFile(keys, typeof mode === "string" ? mode : undefined)),
    commands.registerCommand("setu.stopSharing", () => shareOf(window.activeTextEditor?.document.uri)?.share.end()),
    commands.registerCommand("setu.sendSelection", sendSelection),
    commands.registerCommand("setu.busy", () => link.send({ t: "busy" })),
    workspace.onDidChangeTextDocument(e => {
      const s = shareOf(e.document.uri);
      if (s) { s.share.bind?.changed(); if (e.contentChanges.length) cursor(); }
    }),
    workspace.onDidCloseTextDocument(d => setTimeout(() => {     // a language change also closes and reopens
      const s = shareOf(d.uri);
      if (!s || workspace.textDocuments.some(x => x.uri.toString() === d.uri.toString())) return;
      s.closed = true; s.share.end(s.share.host ? "You closed the file." : undefined);
      files.files.delete(d.uri.path); viewText.delete(d.uri.path);
    }, 500)),
    window.onDidChangeTextEditorSelection(e => { if (e.textEditor === window.activeTextEditor) cursor(); }),
    window.onDidChangeVisibleTextEditors(() => { for (const s of shares.values()) for (const [id, c] of s.cursors) draw(s, c.name, id, c.c); }),
    window.onDidChangeActiveTextEditor(() => { context(); cursor(); }),
    window.onDidChangeWindowState(tellView));
  link = new Link(got, onLink);
  refresh();
  return { shareFile, join, invites, shares, get state() { return state; }, get connected() { return connected; }, send, get lines() { return lines; }, link, colors };   // for the tests
}
function deactivate() { for (const s of [...shares.values()]) s.share.end(); link?.close(); }
module.exports = { activate, deactivate };
