"use strict";
// Live code sharing, without anything from VS Code, so it can be tested on its own.
// The PC that shares the file decides the order of all edits; everyone else follows it.
const ot = require("./ot");
const MAX_SHARE = 100000, MAX_TEXT = 200000, BATCH_MS = 50, WAIT_MS = 5000;

// The edit as places in the text: line and column, the way VS Code wants it.
function places(before, op) {
  const out = []; let at = 0, line = 0, start = 0, ins = "";
  const move = n => { const end = at + n; for (let i; (i = before.indexOf("\n", at)) >= 0 && i < end;) { line++; at = start = i + 1; } at = end; };
  for (const x of op) {
    if (typeof x === "string") { ins = x; continue; }
    const l = line, c = at - start;
    if (x < 0) { move(-x); out.push({ l, c, l2: line, c2: at - start, text: ins }); ins = ""; }
    else { if (ins) out.push({ l, c, l2: l, c2: c, text: ins }); ins = ""; move(x); }
  }
  if (ins) out.push({ l: line, c: at - start, l2: line, c2: at - start, text: ins });
  return out;
}
// What VS Code makes of those places when the text is no longer the one they were made for.
function misplaced(text, list) {
  const starts = [0]; for (let i = -1; (i = text.indexOf("\n", i + 1)) >= 0;) starts.push(i + 1);
  const pos = (l, c) => l >= starts.length ? text.length : Math.min(starts[l] + c, l + 1 < starts.length ? starts[l + 1] - 1 : text.length);
  let out = text;
  for (const p of [...list].reverse()) { const a = pos(p.l, p.c); out = out.slice(0, a) + p.text + out.slice(Math.max(a, pos(p.l2, p.c2))); }
  return out;
}

// Keeps an open editor equal to the shared text while its user keeps typing.
// ed: { text(): string, apply(places): Promise<boolean> }
class Binding {
  constructor(ed, text, onLocal) { this.ed = ed; this.shadow = text; this.onLocal = onLocal; this.out = null; this.next = []; this.fails = 0; this.closed = false; }

  // Call on every change of the editor.
  changed() {
    if (this.closed) return;
    const now = this.ed.text();
    if (this.out && now === ot.apply(this.shadow, this.out)) { this.shadow = now; this.out = null; this.fails = 0; return; }
    if (now === this.shadow) return;
    // If the user typed at the very moment of our edit, VS Code can put the edit in the old
    // place. That is not something the user typed: correct it here and tell nobody.
    if (this.out && this.sent && now === misplaced(this.shadow, this.sent)) {
      this.out = ot.diff(now, ot.apply(this.shadow, this.out)); this.shadow = now; this.sent = null;
      return;
    }
    let mine = ot.diff(this.shadow, now);
    this.shadow = now;
    if (this.out) [this.out, mine] = ot.transform(this.out, mine);
    [this.next, mine] = ot.transform(this.next, mine);
    this.onLocal(mine);
  }

  remote(op) { this.next = ot.compose(this.next, op); this.pump(); }

  async pump() {
    if (this.running) return;
    this.running = true;
    try {
      while (!this.closed) {
        this.changed();                       // nothing typed may be overlooked
        if (!this.out) { this.out = this.next; this.next = []; }
        if (!this.out.length || ot.apply(this.shadow, this.out) === this.shadow) { this.out = null; if (!this.next.length) return; continue; }
        let ok = false;
        this.sent = places(this.shadow, this.out);
        try { ok = await this.ed.apply(this.sent); } catch { }
        this.changed();
        this.sent = null;
        if (this.out && ++this.fails > 50) { this.broken?.(); return; }
        if (this.out) await new Promise(r => setTimeout(r, ok ? 0 : Math.min(5 * this.fails, 100)));   // the user was typing: try again
      }
    } finally { this.running = false; }
  }
  close() { this.closed = true; }
}

class HostShare {
  // send(key, message), change(): the list of people or the state changed
  constructor(o) {
    Object.assign(this, { sid: o.sid, name: o.name, lang: o.lang, mode: o.mode, me: o.me, send: o.send, change: o.change, onCursor: o.onCursor });
    this.host = true; this.guests = new Map(); this.rev = 0; this.log = []; this.first = 0; this.pend = []; this.over = false;
    this.text = o.ed.text();
    this.bind = new Binding(o.ed, this.text, op => { this.pend = ot.compose(this.pend, op); this.timer ??= setTimeout(() => this.flush(), BATCH_MS); });
    this.bind.broken = () => this.end("The editor did not accept the changes.");
  }
  invite(key, name) {
    if (!this.guests.has(key)) this.guests.set(key, { key, name, state: "invited", cid: 0 });
    else this.guests.get(key).state = "invited";
    this.send(key, { s: this.sid, k: "invite", name: this.name, mode: this.mode });
    this.change();
  }
  flush() {
    clearTimeout(this.timer); this.timer = undefined;
    const op = this.pend; this.pend = [];
    if (op.length && !this.over) this.commit(op, null, 0);
  }
  commit(op, by, cid) {
    this.text = ot.apply(this.text, op);
    this.log.push({ op, by, cid }); this.rev++;
    if (this.log.length > 5000) { this.log.splice(0, 1000); this.first += 1000; }
    for (const g of this.guests.values()) if (g.state === "in") this.tellOp(g, this.rev);
    if (this.text.length > MAX_TEXT) this.end("The file became too large to share.");
  }
  tellOp(g, rev) {
    const l = this.log[rev - 1 - this.first];
    this.send(g.key, l.by === g.key ? { s: this.sid, k: "op", rev, cid: l.cid } : { s: this.sid, k: "op", rev, op: l.op });
  }
  doc(g) { this.send(g.key, { s: this.sid, k: "doc", rev: this.rev, text: this.text, name: this.name, lang: this.lang, mode: this.mode }); }

  got(key, m) {
    const g = this.guests.get(key);
    if (!g || this.over) return;
    if (m.k === "join" && g.state !== "out") { this.bind.changed(); this.flush(); g.state = "in"; g.cid = 0; this.doc(g); this.change(); return; }
    if (m.k === "decline" || m.k === "leave") { g.state = "out"; g.why = m.k === "leave" ? "left" : "declined"; this.onCursor?.(key, null); this.change(); return; }
    if (m.k === "noeditor") { g.why = "VS Code is not open there"; this.change(); return; }
    if (g.state !== "in") return;
    if (m.k === "resume") {
      this.flush();
      if (!Number.isSafeInteger(m.rev) || m.rev < this.first || m.rev > this.rev) this.doc(g);
      else { for (let r = m.rev + 1; r <= this.rev; r++) this.tellOp(g, r); this.send(key, { s: this.sid, k: "sync", rev: this.rev }); }
    } else if (m.k === "cur") {
      const c = { a: m.a >>> 0, h: m.h >>> 0 };
      this.onCursor?.(key, g.name, c);
      for (const o of this.guests.values()) if (o !== g && o.state === "in") this.send(o.key, { s: this.sid, k: "cur", id: key, by: g.name, ...c });
    } else if (m.k === "op" && this.mode === "edit") {
      if (!Number.isSafeInteger(m.cid) || m.cid <= g.cid) return;                // already have it
      this.bind.changed(); this.flush();
      if (!ot.valid(m.op, MAX_TEXT) || !Number.isSafeInteger(m.base) || m.base < 0 || m.base > this.rev) return this.kick(g);
      if (m.base < this.first) return this.doc(g);
      let op = m.op;
      try {
        for (let r = m.base; r < this.rev; r++) op = ot.transform(this.log[r - this.first].op, op)[1];
        ot.apply(this.text, op);
      } catch { return this.kick(g); }
      g.cid = m.cid;
      this.commit(op, key, m.cid);
      if (!this.over) this.bind.remote(op);
    }
  }
  kick(g) { g.state = "out"; g.why = "removed: broken data"; this.send(g.key, { s: this.sid, k: "end" }); this.onCursor?.(g.key, null); this.change(); }
  cursor(a, h) { for (const g of this.guests.values()) if (g.state === "in") this.send(g.key, { s: this.sid, k: "cur", id: "", by: this.me(), a, h }); }
  end(why) {
    if (this.over) return;
    if (!why) this.flush();
    this.over = true; this.why = why; clearTimeout(this.timer); this.bind.close();
    for (const g of this.guests.values()) if (g.state !== "out") this.send(g.key, { s: this.sid, k: "end", why });
    this.change();
  }
}

class GuestShare {
  // open(text, share): Promise<ed or null>; for view-only shares setText(text) is called instead
  constructor(o) {
    Object.assign(this, { sid: o.sid, key: o.key, name: o.name, mode: o.mode, send: o.send, change: o.change, open: o.open, setText: o.setText, onCursor: o.onCursor });
    this.host = false; this.rev = -1; this.out = null; this.buf = []; this.cid = 0; this.over = false; this.queue = [];
  }
  join() { this.send(this.key, { s: this.sid, k: "join" }); this.again(); }
  // Ask again when an answer is missing.
  again() {
    clearTimeout(this.timer);
    if (!this.over) this.timer = setTimeout(() => { if (this.rev < 0) this.join(); else if (this.out) this.resume(); }, WAIT_MS);
  }
  resume() { if (this.rev >= 0 && !this.over) { this.send(this.key, { s: this.sid, k: "resume", rev: this.rev }); this.again(); } }

  async got(m) {
    if (this.over) return;
    if (this.opening) { this.queue.push(m); return; }
    if (m.k === "end") return this.end(typeof m.why === "string" ? m.why.slice(0, 200) : "", true);
    if (m.k === "doc") {
      if (typeof m.text !== "string" || m.text.length > MAX_TEXT || !Number.isSafeInteger(m.rev)) return;
      if (this.rev < 0) {
        this.opening = true; this.text = m.text; this.rev = m.rev; this.lang = m.lang;
        const ed = await this.open(m.text, this);
        this.opening = false;
        if (!ed && this.mode === "edit") return this.end("The file could not be opened.");
        if (ed) {
          this.bind = new Binding(ed, m.text, op => this.local(op));
          this.bind.broken = () => this.end("The editor did not accept the changes.");
          this.bind.changed();
        }
        this.change();
        for (const q of this.queue.splice(0)) this.got(q);
      } else {                               // it no longer has the edits in between: start from its text
        this.bind?.changed();
        this.out = null; this.buf = []; this.rev = m.rev;
        const op = ot.diff(this.text, m.text);
        this.show(op);
      }
      return;
    }
    if (this.rev < 0) return;
    if (m.k === "sync") { if (this.out) this.sendOut(); }
    else if (m.k === "cur") this.onCursor?.(String(m.id), String(m.by).slice(0, 40), { a: m.a >>> 0, h: m.h >>> 0 });
    else if (m.k === "op") {
      if (m.rev <= this.rev) return;
      if (m.rev !== this.rev + 1) return this.resume();
      this.bind?.changed();
      if (m.cid && this.out && m.cid === this.out.cid) {
        this.rev = m.rev; this.out = null; clearTimeout(this.timer);
        if (this.buf.length) { const op = this.buf; this.buf = []; this.start(op); }
        return;
      }
      if (!ot.valid(m.op, MAX_TEXT)) return this.end("The share sent broken data.");
      let op = m.op;
      try {
        if (this.out) [op, this.out.op] = ot.transform(op, this.out.op);
        [op, this.buf] = ot.transform(op, this.buf);
        this.show(op);
      } catch { return this.end("The share sent broken data."); }
      this.rev = m.rev;
    }
  }
  show(op) { this.text = ot.apply(this.text, op); if (this.bind) this.bind.remote(op); else this.setText?.(this.text); }
  local(op) {
    if (this.over) return;
    this.text = ot.apply(this.text, op);
    this.buf = ot.compose(this.buf, op);
    if (!this.out && !this.batch) this.batch = setTimeout(() => { this.batch = undefined; if (!this.out && this.buf.length) { const b = this.buf; this.buf = []; this.start(b); } }, BATCH_MS);
  }
  start(op) { this.out = { op, cid: ++this.cid }; this.sendOut(); }
  sendOut() { if (!this.over) { this.send(this.key, { s: this.sid, k: "op", base: this.rev, op: this.out.op, cid: this.out.cid }); this.again(); } }
  cursor(a, h) { if (this.rev >= 0 && !this.over) this.send(this.key, { s: this.sid, k: "cur", a, h }); }
  end(why, quiet) {
    if (this.over) return;
    this.over = true; this.why = why; clearTimeout(this.timer); clearTimeout(this.batch); this.bind?.close();
    if (!quiet) this.send(this.key, { s: this.sid, k: "leave" });
    this.change();
  }
}
module.exports = { Binding, misplaced, HostShare, GuestShare, MAX_SHARE };
