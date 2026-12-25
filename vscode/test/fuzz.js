"use strict";
// Random simultaneous edits. Everyone must end with the same text.
const ot = require("../ot"), { HostShare, GuestShare, misplaced } = require("../share");
let seed = +(process.argv[2] || 1);
const rnd = n => { seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0; return Math.floor(seed / 4294967296 * n); };
const word = () => ["a", "bc", "\n", "తె", "{}", "xyz ", "\"", "🙂"][rnd(8)];
const edit = t => { const at = rnd(t.length + 1), del = rnd(3) ? 0 : rnd(Math.min(6, t.length - at + 1)), ins = del && rnd(2) ? "" : word(); return t.slice(0, at) + ins + t.slice(at + del); };
const assert = (c, m) => { if (!c) { console.log("FAIL", m); process.exit(1); } };

for (let i = 0; i < 200000; i++) {
  let t = "hello world\nline two"; const mk = s => { let u = s; for (let k = 0; k <= rnd(3); k++) u = edit(u); let op = []; let v = s; for (let k = 0; k < 2; k++) { const w = edit(v); op = ot.compose(op, ot.diff(v, w)); v = w; } return [op, v]; };
  const [a, ta] = mk(t), [b, tb] = mk(t);
  assert(ot.apply(t, a) === ta && ot.apply(t, b) === tb, "compose");
  const [a2, b2] = ot.transform(a, b);
  assert(ot.apply(ta, b2) === ot.apply(tb, a2), "transform " + JSON.stringify([a, b]));
  assert(ot.valid(a2, 1000) && ot.valid(b2, 1000), "shape");
}
console.log("PASS  200,000 random pairs of edits merge to the same text");

const sleep = ms => new Promise(r => setTimeout(r, ms));
// An editor like VS Code: edits are applied a little later. If the user typed meanwhile, they are
// refused, or applied in the wrong place.
class Ed {
  constructor(t) { this.t = t; this.v = 0; this.refused = 0; }
  text() { return this.t; }
  type(t) { this.t = t; this.v++; this.on?.(); }
  async apply(places) { const v = this.v; await sleep(rnd(8)); if (v !== this.v) { this.refused++; if (rnd(2)) return false; } this.t = misplaced(this.t, places); this.v++; this.on?.(); return true; }
}
async function round(n, { loss = 0, view = false } = {}) {
  const N = 3, eds = [], guests = []; let host, cut = false, sent = 0;
  const q = new Map();     // every direction keeps its order, like the real connection
  const post = (id, f) => { q.set(id, (q.get(id) || Promise.resolve()).then(() => sleep(rnd(10))).then(() => { sent++; if (!(loss && rnd(100) < loss)) f(); })); };
  const he = new Ed("def main():\n    print(1)\n"); eds.push(he);
  host = new HostShare({ sid: "s", name: "a.py", mode: view ? "view" : "edit", me: () => "H", ed: he, change() { }, send: (k, m) => { m = JSON.parse(JSON.stringify(m)); post("h" + k, () => guests[k].got(m)); } });
  he.on = () => host.bind.changed();
  for (let k = 0; k < N; k++) {
    const g = guests[k] = new GuestShare({ sid: "s", key: "H", name: "a.py", mode: host.mode, change() { }, send: (_, m) => { m = JSON.parse(JSON.stringify(m)); post("g" + k, () => host.got(k, m)); },
      open: async t => { await sleep(rnd(5)); if (view) return null; const e = new Ed(t); eds[k + 1] = e; e.on = () => g.bind?.changed(); return e; }, setText: () => { } });
    host.invite(k, "G" + k); g.join();
  }
  while (guests.some(g => g.rev < 0)) await sleep(20);
  await sleep(20);
  let marks = [];
  for (let i = 0; i < n; i++) {
    const who = view ? 0 : rnd(eds.length), e = eds[who];
    if (rnd(6)) e.type(edit(e.t)); else { const m = `<${who}:${i}>`; e.type(e.t + m); marks.push(m); }
    if (rnd(3) === 0) await sleep(rnd(12));
  }
  for (let i = 0; i < 900; i++) { await sleep(20); const t = host.text; if (!host.pend.length && he.t === t && guests.every((g, k) => (view ? g.text : eds[k + 1].t) === t && !g.out && !g.buf.length && g.rev === host.rev)) break; if (loss && i % 60 === 59) guests.forEach(g => g.resume()); }
  const t = host.text, bad = guests.findIndex((g, k) => (view ? g.text : eds[k + 1].t) !== t);
  const lost = marks.filter(m => t.split(m).length > 2);
  assert(!lost.length, "text was doubled: " + lost);
  assert(he.t === t && bad < 0, `converge guest ${bad}\n${JSON.stringify(t)}\n${JSON.stringify(eds.map(e => e.t))}`);
  const r = eds.reduce((s, e) => s + e.refused, 0);
  host.end(); guests.forEach(g => g.end("x", true));
  return { r, sent };
}
(async () => {
  let r = 0; for (let i = 0; i < 25; i++) r += (await round(150)).r;
  console.log(`PASS  25 sessions, 4 people typing at once, all texts equal (${r} edits collided with typing, half of them landed in the wrong place first)`);
  for (let i = 0; i < 6; i++) await round(100, { loss: 10 });
  console.log("PASS  the same with 1 in 10 messages lost");
  for (let i = 0; i < 5; i++) await round(100, { view: true });
  console.log("PASS  view-only guests follow");
  // hostile guests
  const he = new Ed("secret code"), log = []; const h = new HostShare({ sid: "s", name: "a", mode: "view", me: () => "H", ed: he, change() { }, send: (k, m) => log.push([k, m]) });
  h.got("X", { k: "join" }); h.got("X", { k: "op", base: 0, cid: 1, op: ["x"] }); assert(!log.length && he.t === "secret code", "stranger");
  h.invite("A", "A"); h.got("A", { k: "op", base: 0, cid: 1, op: ["x"] }); h.got("A", { k: "resume", rev: 0 }); assert(log.length === 1, "before joining");
  h.got("A", { k: "join" }); h.got("A", { k: "op", base: 0, cid: 1, op: ["x"] }); await sleep(30); assert(he.t === "secret code", "view-only guest edits");
  h.mode = "edit";
  for (const op of [[999, "x"], [-999], ["a\r"], [1.5], "zz", null, [Infinity], [0], [{}], ["q".repeat(300000)]]) {
    h.guests.get("A").state = "in"; h.got("A", { k: "op", base: 0, cid: ++h.guests.get("A").cid + 1, op }); await sleep(2);
    assert(he.t === "secret code" && h.guests.get("A").state === "out", "bad edit " + JSON.stringify(op)?.slice(0, 30));
  }
  h.got("A", { k: "join" }); assert(h.guests.get("A").state === "out", "removed guest returns");
  console.log("PASS  strangers, uninvited edits, view-only edits and broken edits are refused");
  process.exit(0);
})();
