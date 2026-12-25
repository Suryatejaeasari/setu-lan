"use strict";
// Merging of simultaneous edits. An edit is a list: 5 = keep 5 characters, -3 = delete 3,
// "ab" = insert ab. Whatever is left after the list is kept.

function push(op, x) {
  if (x === 0 || x === "") return;
  const n = op.length - 1, last = op[n];
  if (typeof x === "string") {
    if (typeof last === "string") op[n] = last + x;
    else if (last < 0) {                       // always insert before delete, so equal edits look equal
      if (typeof op[n - 1] === "string") op[n - 1] += x; else op.splice(n, 0, x);
    } else op.push(x);
  } else if (typeof last === "number" && (last < 0) === (x < 0)) op[n] = last + x;
  else op.push(x);
}
function trim(op) { while (op.length && op[op.length - 1] > 0) op.pop(); return op; }

// Walks through an edit in pieces; past the end it keeps everything.
function walker(op) {
  let i = 0, rest = op[0];
  return {
    get cur() { return i < op.length ? rest : Infinity; },
    get done() { return i >= op.length; },
    take(n) {                                  // use up n characters of the current piece
      const len = typeof rest === "string" ? rest.length : Math.abs(rest);
      if (i >= op.length) return;
      if (n >= len) { i++; rest = op[i]; }
      else rest = typeof rest === "string" ? rest.slice(n) : rest < 0 ? rest + n : rest - n;
    }
  };
}
const size = x => typeof x === "string" ? x.length : Math.abs(x);

function apply(text, op) {
  let at = 0; const out = [];
  for (const x of op) {
    if (typeof x === "string") { out.push(x); continue; }
    if (at + Math.abs(x) > text.length) throw new Error("edit does not fit the text");
    if (x > 0) out.push(text.slice(at, at + x));
    at += Math.abs(x);
  }
  out.push(text.slice(at));
  return out.join("");
}

// One edit that does a and then b.
function compose(a, b) {
  const x = walker(a), y = walker(b), op = [];
  while (!x.done || !y.done) {
    if (x.cur < 0) { push(op, x.cur); x.take(Infinity); continue; }
    if (typeof y.cur === "string") { push(op, y.cur); y.take(Infinity); continue; }
    const n = Math.min(size(x.cur), size(y.cur));
    if (typeof x.cur === "string") { if (y.cur > 0) push(op, x.cur.slice(0, n)); }
    else push(op, y.cur > 0 ? n : -n);
    x.take(n); y.take(n);
  }
  return trim(op);
}

// a and b were made at the same time. Returns [a after b, b after a]; both orders give the
// same text. For inserts at the same place, a comes first.
function transform(a, b) {
  const x = walker(a), y = walker(b), a2 = [], b2 = [];
  while (!x.done || !y.done) {
    if (typeof x.cur === "string") { push(a2, x.cur); push(b2, x.cur.length); x.take(Infinity); continue; }
    if (typeof y.cur === "string") { push(a2, y.cur.length); push(b2, y.cur); y.take(Infinity); continue; }
    const n = Math.min(size(x.cur), size(y.cur));
    if (x.cur > 0 && y.cur > 0) { push(a2, n); push(b2, n); }
    else if (x.cur < 0 && y.cur > 0) push(a2, -n);
    else if (x.cur > 0 && y.cur < 0) push(b2, -n);
    x.take(n); y.take(n);
  }
  return [trim(a2), trim(b2)];
}

// The smallest single change from one text to another.
function diff(from, to) {
  let s = 0, e = 0; const m = Math.min(from.length, to.length);
  while (s < m && from[s] === to[s]) s++;
  while (e < m - s && from[from.length - 1 - e] === to[to.length - 1 - e]) e++;
  const op = [];
  push(op, s); push(op, to.slice(s, to.length - e)); push(op, -(from.length - s - e));
  return trim(op);
}

// Edits arrive from another PC: accept only the exact shape above.
function valid(op, max) {
  if (!Array.isArray(op) || op.length > 20000) return false;
  let n = 0;
  for (const x of op) {
    if (typeof x === "string") { if (!x || x.includes("\r")) return false; n += x.length; }
    else if (!Number.isSafeInteger(x) || x === 0 || Math.abs(x) > max) return false;
  }
  return n <= max;
}
module.exports = { apply, compose, transform, diff, valid };
