"use strict";
// The connection to the Setu app on this PC. Setu writes the name of its private pipe into
// the user's own folder; the console's app goes first if both are running.
const net = require("net"), fs = require("fs"), path = require("path");

class Link {
  constructor(got, status) {
    this.got = got; this.status = status; this.up = false; this.closed = false;
    this.dir = process.env.SETU_TEST_DIR || path.join(process.env.LOCALAPPDATA || "", "Setu");
    this.run();
  }
  async run() {
    while (!this.closed) {
      for (const f of ["editor-console.json", "editor-agent.json"]) {
        const pipe = this.pipe(f);
        if (pipe && await this.session(pipe)) break;
      }
      if (!this.closed) await new Promise(r => this.timer = setTimeout(r, 3000));
    }
  }
  pipe(file) {
    try {
      const n = JSON.parse(fs.readFileSync(path.join(this.dir, file), "utf8")).pipe;
      if (!/^setu-[0-9A-F]{32}$/.test(n)) return null;
      return process.platform === "win32" ? "\\\\.\\pipe\\" + n : "/tmp/CoreFxPipe_" + n;
    } catch { return null; }
  }
  // true if it had been connected
  session(pipe) {
    return new Promise(done => {
      const s = net.connect(pipe); let buf = [], was = false;
      s.setEncoding("utf8");
      s.on("connect", () => { was = this.up = true; this.s = s; this.send({ t: "hi" }); this.status(true); });
      s.on("data", d => {
        for (let i; (i = d.indexOf("\n")) >= 0; d = d.slice(i + 1)) {
          const line = buf.join("") + d.slice(0, i); buf = [];
          let m; try { m = JSON.parse(line); } catch { continue; }
          try { this.got(m); } catch (e) { console.error("setu", e); }
        }
        if (d) buf.push(d);
      });
      s.on("error", () => { });
      s.on("close", () => { this.s = null; if (this.up) { this.up = false; this.status(false); } done(was); });
    });
  }
  send(m) { if (this.s && this.up) this.s.write(JSON.stringify(m) + "\n"); }
  close() { this.closed = true; clearTimeout(this.timer); this.s?.end(); }
}
module.exports = { Link };
