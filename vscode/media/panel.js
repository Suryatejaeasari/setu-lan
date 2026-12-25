"use strict";
(() => {
  const api = acquireVsCodeApi(), app = document.getElementById("app");
  let s = null, lines = [], open = api.getState()?.open ?? null, sig = "", drafts = {};
  const el = (tag, cls, text, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text) e.textContent = text; e.append(...kids.filter(Boolean)); return e; };
  const btn = (text, cls, f, title) => { const b = el("button", cls, text); b.onclick = f; if (title) b.title = title; return b; };
  const post = m => api.postMessage(m);
  const go = key => { open = key; api.setState({ open }); lines = []; post({ t: "chat", key }); sig = ""; draw(); };
  const dot = c => el("span", "dot" + (c.on ? c.busy ? " busy" : " on" : ""));
  const doing = c => !c.on ? "Offline" : c.busy ? "Busy" : "Online";

  function line(l) {
    if (l.info) return el("div", "info", l.text);
    const code = l.text.includes("\n");
    return el("div", "msg" + (l.mine ? " mine" : "") + (code ? " code" : ""), "", !l.mine && el("div", "from", l.from), el("div", "text", l.text), el("div", "at", l.at));
  }
  const cards = () => [
    ...s.invites.map(i => el("div", "card", "", el("div", "name", i.name), el("div", "sub", `${i.who} wants to share. You can ${i.mode === "edit" ? "edit" : "only view"}.`),
      el("div", "btns", "", btn("Join", "btn main", () => post({ t: "join", sid: i.sid })), btn("Decline", "btn", () => post({ t: "nojoin", sid: i.sid }))))),
    ...s.shares.map(x => el("div", "card", "", el("div", "name", x.name),
      el("div", "sub", x.host ? `You share it, others can ${x.mode === "edit" ? "edit" : "only view"}` : x.waiting ? `Joining ${x.who}...` : `Shared by ${x.who}, you can ${x.mode === "edit" ? "edit" : "only view"}`),
      ...x.people.map(p => el("div", "sub", `${p.name}: ${p.state === "in" ? "here" : p.state === "out" ? p.why || "left" : p.why || "invited"}`)),
      el("div", "btns", "", btn(x.host ? "Stop sharing" : "Leave", "btn", () => post({ t: "stop", sid: x.sid })))))
  ];

  function draw() {
    if (!s) return;
    const c = open && s.state.chats?.find(x => x.key === open);
    if (open && !c) { open = null; api.setState({ open }); }
    const now = JSON.stringify([s, open]);
    if (now === sig) return;                 // buttons are not replaced under the mouse
    sig = now;
    const old = app.querySelector("textarea"), at = old && document.activeElement === old ? [old.selectionStart, old.selectionEnd] : null;
    const scroll = app.querySelector(".scroll")?.scrollTop ?? 0;
    app.replaceChildren();
    if (!s.up) { app.append(el("div", "empty", "Setu is not running on this PC. Open Setu from the Start menu; this panel connects by itself.")); return; }
    if (c) drawChat(c, at); else { drawList(); app.querySelector(".scroll").scrollTop = scroll; }
  }
  function drawList() {
    const st = s.state, list = el("div", "scroll");
    app.append(el("div", "top", "", el("div", "grow", "", el("div", "name", st.me), el("div", "sub", st.on ? "Connected" : "Connecting...")),
      btn(st.busy ? "Busy" : "Available", st.busy ? "btn main" : "btn", () => post({ t: "busy" }), st.busy ? "No chat notifications. Click to change." : "Click to be busy.")), list);
    if (s.old) list.append(el("div", "card", "", el("div", "", "This extension belongs to another version of Setu. Right-click the Setu icon near the clock and choose Add Setu to VS Code.")));
    list.append(...cards());
    const row = x => btn("", "row", () => go(x.key));
    list.append(el("div", "head", "Chats"));
    for (const x of st.chats || []) {
      const r = row(x), sub = x.state === "wants" ? "Wants to chat with you" : x.state === "asked" ? "Request sent" : x.state === "ended" ? "Ended" : x.key === "#class" ? x.sub : doing(x);
      r.append(dot(x), el("div", "grow", "", el("div", "name", x.name), el("div", "sub", sub)), ...(x.new ? [el("span", "count", String(x.new))] : []));
      list.append(r);
    }
    if (st.people?.length) {
      list.append(el("div", "head", st.peers ? "Online now" : "Online now (student chat is off)"));
      for (const x of st.people) list.append(el("div", "row", "", dot(x), el("div", "grow", "", el("div", "name", x.name), el("div", "sub", x.blocked ? "Blocked" : doing(x))), x.blocked ? btn("Unblock", "link", () => post({ t: "unblock", key: x.key })) : st.peers && !x.busy && btn("Ask to chat", "link", () => { post({ t: "ask", key: x.key }); })));
    }
  }
  function drawChat(c, at) {
    const key = c.key, act = t => () => post({ t, key });
    app.append(el("div", "top", "", btn("\u2190", "btn", () => go(null), "Back"), el("div", "grow", "", el("div", "name", c.name), el("div", "sub", key === "#class" ? c.sub : doing(c)))));
    const a = el("div", "acts"), block = () => btn("Block", "btn", act("block"), "They cannot ask you again. They are not told.");
    if (c.state === "wants") a.append(btn("Accept", "btn main", act("accept")), btn("Decline", "btn", act("decline")), block());
    if (c.state === "asked") a.append(btn("Cancel", "btn", act("end")));
    if (c.share) a.append(btn("Share this file", "btn", () => post({ t: "share" }), "Share the file you have open"));
    if (c.report) a.append(btn("Report", "btn", act("report"), `Send the last messages to ${s.state.chats.find(x => x.key === "#host")?.name}`));
    if (c.state === "open" && !key.startsWith("#") && s.state.people) a.append(block(), btn("End chat", "btn", act("end")));
    if (c.state === "ended") a.append(btn("Delete", "btn", act("remove")));
    if (a.children.length) app.append(a);
    app.append(...cards());
    const sc = el("div", "scroll"), log = el("div", "log"); log.id = "log";
    log.append(...lines.map(line)); sc.append(log); app.append(sc); sc.scrollTop = 1e9;
    const box = el("textarea"); box.disabled = !c.can; box.maxLength = 2000; box.value = drafts[key] || "";
    box.placeholder = c.can ? "Write a message" : key === "#class" ? "Replies are off" : "Not possible right now";
    const fire = () => { if (box.value.trim() && c.can) { post({ t: "send", key, text: box.value }); box.value = drafts[key] = ""; } };
    box.oninput = () => drafts[key] = box.value;
    box.onkeydown = e => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); fire(); } };
    const b = btn("Send", "btn main", fire); b.disabled = !c.can;
    app.append(el("div", "write", "", box, b));
    if (at) { box.focus(); box.setSelectionRange(...at); }
  }
  addEventListener("message", ({ data: m }) => {
    if (m.t === "state") { s = m; if (open && m.chatKey !== open) post({ t: "chat", key: open }); draw(); }
    else if (m.key === open && (m.t === "log" || m.t === "line")) {
      const log = document.getElementById("log");
      if (m.t === "log") { lines = m.lines; log?.replaceChildren(...lines.map(line)); } else { lines.push(...m.lines); log?.append(...m.lines.map(line)); }
      const sc = log?.parentElement; if (sc) sc.scrollTop = 1e9;
    }
  });
  post({ t: "ready" });
})();
