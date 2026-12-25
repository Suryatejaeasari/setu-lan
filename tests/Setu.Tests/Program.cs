using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Setu.Core;

int fails = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) fails++; }
async Task<bool> Until(Func<bool> f, int ms = 4000)
{
    var sw = Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < ms) { if (f()) return true; await Task.Delay(2); }
    return f();
}
int port = 50611;
SetuConfig Cfg(string? pin = null, int? p = null) => new() { Port = p ?? port, ConsolePin = pin, Console = "127.0.0.1", Sender = "ADMIN" };
string dir = Path.Combine(Path.GetTempPath(), "setu-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
Host.Dir = dir;

var a = new Host(Cfg()); a.Do(s => { s.MaxPerIp = 100; s.ChatOn = true; s.AllowReplies = true; });
var pcs = Enumerable.Range(1, 18).Select(i => new Agent($"PC{i:00}", Cfg())).ToList();
Check("18 new PCs wait for approval", await Until(() => a.Get(s => s.Waiting.Count) == 18));
a.Do(s => s.AdminGroupSend("secret before approval")); pcs[0].Link.SendChat("sneaky"); await Task.Delay(300);
Check("unapproved PCs get nothing and can send nothing", pcs.All(p => p.Chat.Count == 0 && p.State == LinkState.Waiting) && a.Get(s => s.Group.Count == 1 && s.Pcs.Count == 0));
Check("both sides show the same ID", a.Get(s => s.Waiting.First(w => w.Name == "PC01").Code) == pcs[0].Link.Code);
a.Do(s => s.ApproveAll());
Check("18 agents connect after approval", await Until(() => pcs.All(p => p.On)));

await Until(() => pcs.All(p => p.Chat.Count == 2)); foreach (var p in pcs) p.Clear();
// latency: admin -> all 18, and student -> all 18
var down = new List<double>(); var up = new List<double>();
for (int i = 0; i < 40; i++)
{
    string t = "m" + i; var sw = Stopwatch.StartNew();
    a.Do(s => s.AdminGroupSend(t));
    await Until(() => pcs.All(p => p.Chat.Any(c => c.Text == t))); down.Add(sw.Elapsed.TotalMilliseconds);
    t = "s" + i; sw.Restart(); pcs[i % 18].Link.SendChat(t);
    await Until(() => pcs.All(p => p.Chat.Any(c => c.Text == t))); up.Add(sw.Elapsed.TotalMilliseconds);
}
down.Sort(); up.Sort();
Console.WriteLine($"      admin->18 PCs median {down[20]:0.0} ms, worst {down[^1]:0.0} | student->18 PCs median {up[20]:0.0} ms, worst {up[^1]:0.0}");
Check("everyone has all 80 lines, once, in order", pcs.All(p => p.Chat.Count == 80 && p.Chat.Zip(p.Chat.Skip(1)).All(z => z.First.Seq < z.Second.Seq)));

a.Do(s => s.NotifyOne("PC03", "hi")); a.Do(s => s.AdminDmSend("PC04", "psst"));
Check("notification reaches only its PC", await Until(() => pcs[2].Notes.Count == 1) && pcs.Sum(p => p.Notes.Count) == 1);
Check("private message reaches only its PC", await Until(() => pcs[3].Dm.Count == 1) && pcs.Sum(p => p.Dm.Count) == 1);
Check("notification is confirmed", await Until(() => a.Get(s => s.Pcs["PC03"].NotifyQ.Count) == 0));

a.Do(s => s.AllowReplies = false); pcs[0].Link.SendChat("blocked");
Check("refused message is reported back", await Until(() => pcs[0].Refused == 1));
a.Do(s => s.AllowReplies = true);

// ---- student to student ----
Agent x = pcs[10], y = pcs[11], z = pcs[12];   // PC11, PC12, PC13
int Ev(Agent g, string what, string from) => g.Events.Count(e => e.What == what && e.From == from);
x.Link.SendPeer("PC12", "ask");
Check("asking is refused while student chat is off", await Until(() => x.Nos.Count == 1) && y.Events.Count == 0);
a.Do(s => s.PeersOn = true);
x.Link.SendPeer("PC12", "text", "no consent");
Check("text without consent is refused", await Until(() => x.Nos.Count == 2) && y.Events.Count == 0);
x.Link.SendPeer("PC12", "ask"); await Until(() => Ev(y, "ask", "PC11") == 1);
x.Link.SendPeer("PC12", "text", "still no consent"); x.Link.SendPeer("PC12", "accept");
Check("asker cannot accept for the other", await Until(() => x.Nos.Count == 4) && Ev(y, "text", "PC11") == 0);
y.Link.SendPeer("PC11", "accept"); await Until(() => Ev(x, "accept", "PC12") == 1);
x.Link.SendPeer("PC12", "text", "private words"); y.Link.SendPeer("PC11", "text", "reply");
Check("accepted chat works both ways", await Until(() => Ev(y, "text", "PC11") == 1 && Ev(x, "text", "PC12") == 1));
Check("nobody else receives it", pcs.Except(new[] { x, y }).All(p => p.Events.Count == 0));
z.Link.SendPeer("PC12", "text", "intruder");
Check("third PC cannot join", await Until(() => z.Nos.Count == 1) && Ev(y, "text", "PC13") == 0);
Check("console keeps no copy", await Until(() => a.Get(s => s.Queued) == 0) && a.Get(s => s.Group.All(g => g.Text != "private words") && s.Pcs.Values.All(p => p.Dm.All(d => d.Text != "private words"))));
x.Link.SendReport("PC12", new() { new ChatLine { Owner = "PC12", Text = "rude", From = "FORGED" }, new ChatLine { Owner = "PC11", Text = "stop" } });
Check("report arrives, names set by the console", await Until(() => a.Get(s => s.Reports.Count == 1 && s.Reports[0].Lines[0].From == "PC12" && s.Reports[0].Lines.Count == 2)));

z.Link.SendPeer("PC12", "ask"); await Until(() => Ev(y, "ask", "PC13") == 1); y.Link.SendPeer("PC13", "block");
Check("blocking looks like a normal no", await Until(() => Ev(z, "decline", "PC12") == 1));
z.Link.SendPeer("PC12", "ask");
Check("blocked PC cannot ask again", await Until(() => z.Nos.Count == 2) && Ev(y, "ask", "PC13") == 1);
z.Link.SendBusy(true); await Until(() => x.Room.Any(q => q.Name == "PC13" && q.Busy)); x.Link.SendPeer("PC13", "ask");
Check("busy PC is not disturbed", await Until(() => x.Nos.Count == 5) && z.Events.Count == 1); z.Link.SendBusy(false);

a.Do(s => s.MyBusy = true);
Check("students see that the console is busy", await Until(() => y.Room.Any(q => q.Host && q.Busy)));
a.Do(s => s.MyBusy = false); Check("and when it is free again", await Until(() => y.Room.Any(q => q.Host && !q.Busy)));
z.Link.SendBusy(true); Check("the console sees a busy student", await Until(() => a.Get(s => LabServer.IsBusy(s.Pcs["PC13"]))));
int zc = z.Chat.Count; a.Do(s => { s.AdminGroupSend("to all"); s.NotifyOne("PC13", "to you"); });
Check("a busy PC still receives class chat and notifications", await Until(() => z.Chat.Count == zc + 1 && z.Notes.Any(n => n.Text == "to you")));
a.Do(s => { s.AdminDmSend("PC13", "quiet"); s.AdminDmSend("PC13", "loud", true); }); z.Link.SendDm("answer");
Check("only messages marked 'notify anyway' are loud", await Until(() => z.Dm.Count == 3) && z.Dm.All(d => d.Loud == (d.Text == "loud")));
z.Link.SendBusy(false); foreach (var p in pcs) p.Clear2("to all");

// names
x.Link.SendNick("  Ravi\u200b  K "); Check("name is cleaned and shown on the map", await Until(() => y.Room.Any(q => q.Name == "PC11" && q.Show == "Ravi K")));
z.Link.SendNick("ravi k"); Check("duplicate name is refused", await Until(() => z.NickNo == 1));
z.Link.SendNick("admin"); Check("the console's name is refused", await Until(() => z.NickNo == 2));
z.Link.SendNick("PC01"); Check("another PC's name is refused", await Until(() => z.NickNo == 3));
Check("map has everyone and nothing technical", y.Room.Count == 19 && y.Room.Count(q => q.Host) == 1);
a.Do(s => { s.Pcs["PC11"].X = 777; s.RoomChanged(); }); Check("moving a tile updates students' maps", await Until(() => y.Room.Any(q => q.Name == "PC11" && q.X == 777)));
a.Do(s => s.AllowNaming = false); Check("naming off shows PC names", await Until(() => y.Room.Any(q => q.Name == "PC11" && q.Show == "PC11"))); a.Do(s => s.AllowNaming = true);

// restart = private chat gone
a.Do(s => s.AdminDmSend("PC11", "for the old student")); await Until(() => x.Dm.Count == 1); await Task.Delay(100);
x.Link.Stop(); var x2 = pcs[10] = new Agent("PC11", Cfg(), x.Key);
Check("restart ends the chat for the other side", await Until(() => Ev(y, "end", "PC11") == 1));
await Until(() => x2.On); await Task.Delay(300);
Check("next student on that PC sees no private messages", x2.Dm.Count == 0 && x2.Events.Count == 0 && x2.Chat.Count == a.Get(s => s.Group.Count));
x2.Link.SendPeer("PC12", "ask"); await Until(() => Ev(y, "ask", "PC11") == 2); y.Link.SendPeer("PC11", "accept"); await Until(() => Ev(x2, "accept", "PC12") == 1);
a.Do(s => s.PeersOn = false);
Check("switching student chat off ends all chats", await Until(() => Ev(x2, "end", "PC12") == 1 && Ev(y, "end", "PC11") == 2));
for (int i = 0; i < 60; i++) z.Link.SendPeer("PC12", "text", "spam");
Check("flooding is limited", await Until(() => z.Nos.Any(n => n!.StartsWith("Too many"))));
await Task.Delay(100);

// one PC goes away and comes back
pcs[5].Link.Stop();
Check("lost PC is noticed at once", await Until(() => a.Get(s => s.Pcs["PC06"].Dropped), 1000));
a.Do(s => s.NotifyOne("PC06", "while away"));
pcs[5] = new Agent("PC06", Cfg(), pcs[5].Key);
Check("it gets the queued notification", await Until(() => pcs[5].Notes.Count == 1));
Check("it gets the chat history", await Until(() => pcs[5].Chat.Count == a.Get(s => s.Group.Count)));

// console restarts
a.Stop();
Check("agents notice the console closing", await Until(() => pcs.All(p => !p.On)) && pcs.All(p => p.Byes == 1));
Check("sending offline says 'not connected'", !pcs[1].Link.SendChat("typed offline"));
await Task.Delay(1500);
int before = pcs[7].Chat.Count;
a = new Host(Cfg()); a.Do(s => { s.MaxPerIp = 100; s.ChatOn = true; s.AllowReplies = true; });
Check("agents reconnect by themselves, still approved", await Until(() => pcs.All(p => p.On), 15000));
Check("offline message arrives, once", await Until(() => pcs.All(p => p.Chat.Count(c => c.Text == "typed offline") == 1)));
a.Do(s => s.AdminGroupSend("after restart"));
Check("new chat arrives after a console restart", await Until(() => pcs.All(p => p.Chat.Count(c => c.Text == "after restart") == 1)));

// big history + unicode
string big = new string('\u0C38', 2000);
a.Do(s => { for (int i = 0; i < 520; i++) s.AdminGroupSend(big); });
var late = new Agent("LATE", Cfg()); await Until(() => a.Get(s => s.Waiting.Count) == 1); a.Do(s => s.ApproveAll());
Check("late PC gets a full history of long Telugu messages", await Until(() => late.Chat.Count == 500, 15000) && late.Chat[^1].Text == big);

// ---- discovery: wrong address in setu.json, the PC asks the network ----
var lost = new Agent("PC10", new SetuConfig { Port = port, Console = "192.0.2.1", ConsolePin = Identity.Pin(Host.Cert(dir)) }, pcs[9].Key, "192.0.2.2");
Check("PC with a wrong address finds the console", await Until(() => lost.On, 12000)); lost.Link.Stop();
var unsure = new Agent("PC10", new SetuConfig { Port = port, Console = null }, pcs[9].Key);
await Task.Delay(3000); Check("PC without a pin does not ask strangers", unsure.State == LinkState.Searching); unsure.Link.Stop();

// ---- attacks ----
var imp = new Agent("PC02", Cfg());   // another key claims an approved name
Check("impostor PC is held and flagged", await Until(() => a.Get(s => s.Waiting.Any(w => w.Name == "PC02" && w.Suspicious))));
a.Do(s => s.ApproveAll()); await Task.Delay(200);
Check("'Approve all' skips the impostor", imp.State == LinkState.Waiting && a.Get(s => s.Waiting.Count) == 1);
a.Do(s => s.RefusePc(s.Waiting[0].Print));
Check("refused PC stays out", await Until(() => a.Get(s => s.Waiting.Count) == 0) && !imp.On); await Task.Delay(1500);
Check("refused PC does not reappear", a.Get(s => s.Waiting.Count) == 0); imp.Link.Stop();

string realPin = Identity.Pin(Host.Cert(dir));
var fake = Identity.Console(Path.Combine(dir, "fake.bin"), b => b, b => b);
var fl = new TcpListener(IPAddress.Loopback, 50612); fl.Start();
string? stolen = null; bool relayed = false, relayAccepted = false;
_ = Task.Run(async () =>
{
    while (true)
    {
        var c = await fl.AcceptTcpClientAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                var t = new SslStream(c.GetStream()); await t.AuthenticateAsServerAsync(fake);
                // pass the real console's challenge to the victim, and the victim's answer back
                using var rc = new TcpClient(); await rc.ConnectAsync("127.0.0.1", port);
                var rt = new SslStream(rc.GetStream(), false, (_, _, _, _) => true); await rt.AuthenticateAsClientAsync("setu");
                var rr = new StreamReader(rt); var vr = new StreamReader(t);
                await t.WriteAsync(Encoding.UTF8.GetBytes(await rr.ReadLineAsync() + "\n"));
                stolen = await vr.ReadLineAsync();
                await rt.WriteAsync(Encoding.UTF8.GetBytes(stolen + "\n")); relayed = true;
                relayAccepted = await rr.ReadLineAsync() != null;
            }
            catch { }
        });
    }
});
var pinned = new Agent("PC08", Cfg(realPin, 50612), pcs[7].Key);
Check("agent refuses a fake console", await Until(() => pinned.State == LinkState.WrongConsole || pinned.SawWrong) && stolen == null); pinned.Link.Stop();
var naive = new Agent("PC08", Cfg(null, 50612), pcs[7].Key);   // no pin yet: talks to the fake one
Check("relayed identity is refused by the real console", await Until(() => relayed) && !await Until(() => relayAccepted, 1000)); naive.Link.Stop();

async Task<string?> Raw(string? line)
{
    using var c = new TcpClient(); await c.ConnectAsync("127.0.0.1", port);
    var t = new SslStream(c.GetStream(), false, (_, _, _, _) => true); await t.AuthenticateAsClientAsync("setu");
    var rd = new StreamReader(t); await rd.ReadLineAsync();
    await t.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
    try { return await rd.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { return null; }
}
Check("replayed identity is refused", await Raw(stolen) == null);
Check("no identity is refused", await Raw(new JsonObject { ["kind"] = "hello", ["name"] = "PC01" }.ToJsonString()) == null);
Check("huge packet before approval is refused", await Raw(new string('x', 100_000)) == null);
using (var plain = new TcpClient())
{
    await plain.ConnectAsync("127.0.0.1", port); await plain.GetStream().WriteAsync("{\"p\":\"old\"}\n"u8.ToArray());
    Check("old agent is named in the log", await Until(() => File.ReadAllText(Path.Combine(dir, "log.txt")).Contains("OLD agent at 127.0.0.1")));
}
a.Do(s => s.Forget("PC09"));
Check("removed PC must be approved again", await Until(() => a.Get(s => s.Waiting.Any(w => w.Name == "PC09" && !w.Suspicious)), 8000));
a.Do(s => s.ApproveAll()); await Until(() => pcs[8].On);

var junk = new TcpClient(); await junk.ConnectAsync("127.0.0.1", port);
try { await junk.GetStream().WriteAsync(new byte[3 << 20]); } catch { }
Check("console survives a junk flood", await Until(() => pcs.All(p => p.On)) );

// ---- VS Code: code sharing and the private pipe ----
{
    string C(string k, string extra = "") => "{\"s\":\"0123456789abcdef01234567\",\"k\":\"" + k + "\"" + extra + "}";
    x = pcs[10]; var codeIn = new ConcurrentQueue<string>(); a.Do(s => { s.PeersOn = true; s.CodeIn = (pc, d) => codeIn.Enqueue(pc + d); });
    int Codes(Agent g) => g.Codes.Count;
    x.Link.SendCode("PC12", C("invite")); await Task.Delay(300);
    Check("code without an accepted chat is refused", Codes(y) == 0 && x.Nos.Any(n => n!.Contains("no open chat")));
    x.Link.SendPeer("PC12", "ask"); await Until(() => Ev(y, "ask", "PC11") >= 1); await Task.Delay(200); x.Link.SendCode("PC12", C("invite")); await Task.Delay(300);
    Check("code before the other accepts is refused", Codes(y) == 0);
    y.Link.SendPeer("PC11", "accept"); await Task.Delay(300); x.Link.SendCode("PC12", C("invite"));
    Check("code passes in an accepted chat, to that PC only", await Until(() => Codes(y) == 1) && y.Codes[0].To == "PC11" && pcs.All(p => p == y || Codes(p) == 0) && codeIn.IsEmpty);
    z.Link.SendCode("PC12", C("op")); z.Link.SendCode("NOBODY", C("op")); await Task.Delay(300); Check("a third PC cannot push code", Codes(y) == 1);
    z.Link.SendCode("#host", C("invite")); Check("code reaches the console, with the real sender", await Until(() => codeIn.Count == 1) && codeIn.First().StartsWith("PC13"));
    a.Do(s => s.SendCode("PC13", C("doc"))); Check("and back", await Until(() => Codes(z) == 1) && z.Codes[0].To == "#host");
    string bigCode = new string('"', 100_000); x.Link.SendCode("PC12", bigCode); Check("the largest allowed file passes", await Until(() => Codes(y) == 2) && y.Codes[1].Text == bigCode);
    Check("too large is not sent", !x.Link.SendCode("PC12", new string('\u0C38', 400_000)) && x.On);
    for (int i = 0; i < 4000; i++) x.Link.SendCode("PC12", C("op")); Check("flooding with code is limited", await Until(() => x.Nos.Any(n => n!.StartsWith("Too much")), 8000) && Codes(y) < 3100);
    x.Link.SendPeer("PC12", "end"); await Task.Delay(11000); int had = Codes(y); x.Link.SendCode("PC12", C("op")); await Task.Delay(300); Check("ending the chat ends the sharing", Codes(y) == had);
    a.Do(s => s.PeersOn = false);

    // the pipe, as VS Code uses it
    var hq = new BlockingCollection<Action>(); new Thread(() => { foreach (var f in hq.GetConsumingEnumerable()) f(); }) { IsBackground = true }.Start();
    var sent = new ConcurrentQueue<string>(); var got = new ConcurrentQueue<EdMsg>(); string info = Path.Combine(dir, "editor.json");
    var hub = new EditorHub(info, hq.Add, _ => { }) { Log = k => new() { new EdLine("A", "old line", false, false, "") } };
    hub.SendCode = (k, d) => sent.Enqueue(k + d); hub.Got = got.Enqueue; hub.Start();
    T In<T>(Func<T> f) { var t = new TaskCompletionSource<T>(); hq.Add(() => t.SetResult(f())); return t.Task.Result; }
    async Task<(System.IO.Pipes.NamedPipeClientStream, StreamReader)> Vs(string first = "{\"t\":\"hi\"}")
    {
        var pn = (string)JsonNode.Parse(File.ReadAllText(info))!["pipe"]!; var c = new System.IO.Pipes.NamedPipeClientStream(".", pn, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await c.ConnectAsync(3000); await c.WriteAsync(Encoding.UTF8.GetBytes(first + "\n")); return (c, new StreamReader(c));
    }
    async Task<string?> Rd(StreamReader r) { try { return await r.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { return null; } }
    hq.Add(() => hub.State(new EdMsg { Me = "me", On = true }));
    Check("invitation with VS Code closed: Setu notifies and tells the sender", In(() => hub.Code("PC01", C("invite", ",\"name\":\"a\\nb.py\""))) == "ab.py" && sent.Count == 1 && sent.First().Contains("noeditor"));
    var (c1, r1) = await Vs();
    var l1 = await Rd(r1); var l2 = await Rd(r1);
    Check("VS Code opened later still gets it", l1!.Contains("\"state\"") && l2!.Contains("invite"));
    await c1.WriteAsync(Encoding.UTF8.GetBytes("{\"t\":\"view\",\"key\":\"PC01\",\"on\":true}\n{\"t\":\"send\",\"key\":\"PC01\",\"text\":\"hey\"}\n"));
    Check("the open chat is sent and counts as being read", (await Rd(r1))!.Contains("old line") && await Until(() => got.Count == 1) && In(() => hub.IsLookingAt("PC01")) && !In(() => hub.IsLookingAt("PC02")));
    await c1.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t = "code", key = "PC01", data = C("join") }) + "\n")); await Until(() => sent.Count == 2);
    c1.Dispose(); Check("closing VS Code leaves the share", await Until(() => sent.Any(s => s.Contains("leave"))) && !In(() => hub.IsLookingAt("PC01")));
    var (c2, r2) = await Vs("{\"t\":\"send\",\"key\":\"PC01\",\"text\":\"x\"}"); Check("a program that does not greet is dropped", await Rd(r2) == null && got.Count == 1);
    var (c3, r3) = await Vs(); await Rd(r3); await c3.WriteAsync("garbage\n"u8.ToArray()); Check("garbage closes only that connection", await Rd(r3) == null); var (c4, r4) = await Vs(); Check("the next one works", (await Rd(r4))!.Contains("state"));
    foreach (var bad in new[] { "", "x", "[]", "5", "{\"s\":5}", "{\"s\":\"\",\"k\":\"invite\"}" }) In(() => hub.Code("PC01", bad)); Check("broken code messages are ignored", (await Task.WhenAny(r4.ReadLineAsync(), Task.Delay(400))) is not Task<string?>);
    Check("extension version matches", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vscode-package.json")).Contains($"\"version\": \"{EditorHub.ExtensionVersion}\""));
    hub.Stop(); Check("closing Setu removes the pipe name", !File.Exists(info));
}

// ---- updates ----
string msi = Path.Combine(dir, "agent.msi"), orders = Path.Combine(dir, "updates.json");
File.WriteAllBytes(msi, RandomNumberGenerator.GetBytes(20_000_000));
var ucfg = Cfg(realPin);
string U(string n) => a.Get(s => s.UpdateText(s.Pcs[n]));
var svc = Enumerable.Range(1, 18).Where(i => i != 18).Select(i => new Svc($"PC{i:00}", ucfg, "1.6.0")).ToList();
await Task.Delay(800);
Check("a PC without 1.6 is reported as needing a visit", a.Get(s => { s.SetPackage(UpdatePackage.Open(msi, "1.7.0"), orders); return s.UpdateText(s.Pcs["PC01"]); }).StartsWith("Needs one visit"));
foreach (var p in pcs) p.Link.Stop();
var pcs6 = pcs.Select((p, i) => new Agent($"PC{i + 1:00}", Cfg(), p.Key, null, "1.6.0")).ToList(); await Until(() => pcs6.All(p => p.On), 12000);
await Task.Delay(500);
Check("nothing is sent before you order it", svc.All(s => s.Got == null) && U("PC01") == "Update available");
a.Do(s => s.OrderUpdate("PC01"));
Check("one PC gets the exact installer", await Until(() => svc[0].Got != null, 15000) && svc[0].Got!.AsSpan().SequenceEqual(File.ReadAllBytes(msi)) && svc.Skip(1).All(s => s.Got == null));
Check("its state is shown", await Until(() => U("PC01") == "Installing"));
svc[0].Restart("1.7.0"); pcs6[0].Link.Stop(); pcs6[0] = new Agent("PC01", Cfg(), pcs6[0].Key, null, "1.7.0");
Check("after the install it is up to date and not sent again", await Until(() => U("PC01") == "Up to date", 8000) && !a.Get(s => s.IsOrdered(s.Pcs["PC01"])));

int peak = 0; svc[1].Answer = "Windows Installer error 1603";
var usw = Stopwatch.StartNew();
a.Do(s => s.OrderUpdate(s.Pcs.Keys.ToArray()));
bool all = await Until(() => { peak = Math.Max(peak, a.Get(s => s.Pcs.Values.Count(p => s.UpdateText(p).StartsWith("Downloading")))); return svc.All(s => s.Got != null); }, 60000);
Console.WriteLine($"      16 PCs x 20 MB in {usw.Elapsed.TotalSeconds:0.0} s, at most {peak} at once");
Check("update all: a few at a time, everyone served", all && peak is > 0 and <= 4);
Check("a failed install is shown with its reason", await Until(() => U("PC02").StartsWith("Failed: Windows Installer error 1603"), 12000));
int runs = svc[1].Installs; await Task.Delay(4000); Check("a failed install is not repeated by itself", svc[1].Installs == runs);
svc[1].Answer = null; a.Do(s => s.OrderUpdate("PC02")); Check("a new click tries again", await Until(() => svc[1].Installs == runs + 1, 15000));
Check("the lab still works during updates", pcs6.All(p => p.On));
Check("a PC that is on without its service is explained", U("PC18").StartsWith("Its update service is not running"));

// PC18 was off; the console restarts; then PC18 comes back
a.Stop(); await Task.Delay(1000);
a = new Host(Cfg()); a.Do(s => { s.MaxPerIp = 100; s.Pcs["PC18"] = new Pc { Name = "PC18" }; s.SetPackage(UpdatePackage.Open(msi, "1.7.0"), orders); });
var s18 = new Svc("PC18", ucfg, "1.6.0");
Check("an order survives a console restart", await Until(() => s18.Got != null, 20000));
s18.Restart("1.6.0");   // Windows rolled the install back
Check("an undone install is reported", await Until(() => U("PC18").StartsWith("Failed: Windows undid"), 12000));
s18.Stop();

// attacks on the service
var noPin = new Svc("PC18", Cfg(), "1.6.0"); await Task.Delay(1500);
Check("without a console identity the service does nothing", noPin.Log.Any(l => l.Contains("updates are off"))); noPin.Stop();
var toFake = new Svc("PC18", Cfg(realPin, 50612), "1.6.0"); await Task.Delay(1500);
Check("the service refuses a fake console", toFake.Got == null && toFake.Log.Any(l => l.Contains("certificate") || l.Contains("127.0.0.1:"))); toFake.Stop();
async Task<(Svc, string?)> Evil(int p, Msg offer, byte[] body, long lie = 0)   // the real identity, but bad content
{
    var l = new TcpListener(IPAddress.Loopback, p); l.Start(); string? reply = null;
    _ = Task.Run(async () =>
    {
        using var c = await l.AcceptTcpClientAsync(); var t = new SslStream(c.GetStream()); await t.AuthenticateAsServerAsync(Host.Cert(dir));
        var rd = new StreamReader(t);
        async Task W(JsonObject o) => await t.WriteAsync(Encoding.UTF8.GetBytes(o.ToJsonString() + "\n"));
        await W(new() { ["kind"] = "challenge", ["id"] = "x" }); await rd.ReadLineAsync();
        await W(new() { ["kind"] = "offer", ["id"] = "evil", ["ver"] = offer.Ver, ["size"] = offer.Size, ["sha"] = offer.Sha });
        while (await rd.ReadLineAsync() is { } q)
        {
            var o = JsonNode.Parse(q)!;
            if ((string?)o["kind"] == "get") await W(new() { ["kind"] = "part", ["at"] = (o["at"]?.GetValue<long>() ?? 0L) + lie, ["data"] = Convert.ToBase64String(body) });
            if ((string?)o["kind"] == "upd") reply = (string?)o["what"] + ": " + (string?)o["text"];
        }
    });
    var v = new Svc("PC18", Cfg(realPin, p), "1.6.0"); await Until(() => reply != null, 6000); l.Stop(); v.Stop(); return (v, reply);
}
var body = RandomNumberGenerator.GetBytes(1000); string sha = Convert.ToHexString(SHA256.HashData(body));
foreach (var (what, off, lie, want) in new (string, Msg, long, string)[] {
    ("a changed installer", new Msg { Ver = "1.7.0", Size = 1000, Sha = new string('A', 64) }, 0, "fingerprint"),
    ("an installer without a fingerprint", new Msg { Ver = "1.7.0", Size = 1000 }, 0, "fingerprint"),
    ("an older version", new Msg { Ver = "1.5.0", Size = 1000, Sha = sha }, 0, "not newer"),
    ("the same version", new Msg { Ver = "1.6.0", Size = 1000, Sha = sha }, 0, "not newer"),
    ("an impossible size", new Msg { Ver = "1.7.0", Size = 1L << 40, Sha = sha }, 0, "size"),
    ("more data than announced", new Msg { Ver = "1.7.0", Size = 500, Sha = sha }, 0, "damaged"),
    ("data from the wrong place", new Msg { Ver = "1.7.0", Size = 1000, Sha = sha }, 7, "damaged") })
{
    var (v, reply) = await Evil(50620 + Random.Shared.Next(2000), off, body, lie);
    if (reply?.Contains(want) != true) Console.WriteLine($"      got: {reply} | {string.Join(" | ", v.Log)}");
    Check($"the service refuses {what}", v.Installs == 0 && reply?.StartsWith("failed") == true && reply.Contains(want) && Directory.GetFiles(v.Dir, "*.msi").Length == 0);
}
// attacks on the console
a.Do(s => s.OrderUpdate("PC18"));
Check("unknown PC gets no update connection", await Raw(new JsonObject { ["kind"] = "updater", ["name"] = "NOBODY", ["ver"] = "1.0.0" }.ToJsonString()) == null);
a.Do(s => s.StallMs = 1500);
Check("a PC that stops downloading frees its place", (await Raw(new JsonObject { ["kind"] = "updater", ["name"] = "PC18", ["ver"] = "1.0.0" }.ToJsonString()))?.Contains("offer") == true
    && await Until(() => !U("PC18").StartsWith("Downloading"), 25000));
a.Do(s => s.CancelUpdate("PC18")); Check("an update can be cancelled", !a.Get(s => s.IsOrdered(s.Pcs["PC18"])));
foreach (var s in svc) s.Stop();
pcs = pcs6; await Until(() => pcs.All(p => p.On), 12000);

// the installer for the lab PCs: only an identity and an address may go into it
Check("addresses and PC names are accepted", new[] { "10.0.0.5", "192.168.0.10", "LAB-CONSOLE", "console.lab.local" }.All(LabInstaller.IsAddress));
Check("anything else is refused", !new[] { "", " ", "1.2.3", "1.2.3.400", "10.0.0.5'", "[SystemFolder]", "a b", "x`y", new string('a', 300) }.Any(LabInstaller.IsAddress));
Check("a wrong identity is refused", new[] { "", "1234", new string('Z', 64), new string('\'', 64) }.All(p => { try { LabInstaller.Make("none", "none", p, null); return false; } catch (ArgumentException) { return true; } }));
Check("the address of this PC is usable", LabInstaller.MyAddress() is var mine && (mine == "" || LabInstaller.IsAddress(mine)));

// idle cost
var me = Process.GetCurrentProcess(); await Task.Delay(500);
var c0 = me.TotalProcessorTime; await Task.Delay(20000); me.Refresh();
Console.WriteLine($"      idle CPU, console + 19 agents together: {(me.TotalProcessorTime - c0).TotalMilliseconds / 200:0.00} % of one core");
Check("still connected after 20 s idle", pcs.All(p => p.On));
Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails;

sealed class Host   // stands in for the UI thread
{
    public static string Dir = "";
    public static X509Certificate2 Cert(string d) => Identity.Console(Path.Combine(d, "console.bin"), b => b, b => b);
    readonly BlockingCollection<Action> _q = new();
    readonly LabServer _s;
    public Host(SetuConfig c)
    {
        new Thread(() => { foreach (var x in _q.GetConsumingEnumerable()) x(); }) { IsBackground = true }.Start();
        _s = new LabServer(c, Cert(Dir), _q.Add, Path.Combine(Dir, "log.txt"), Path.Combine(Dir, "approved.json"));
        _s.Start();
    }
    public void Do(Action<LabServer> f) => _q.Add(() => f(_s));
    public T Get<T>(Func<LabServer, T> f) { var t = new TaskCompletionSource<T>(); _q.Add(() => t.SetResult(f(_s))); return t.Task.Result; }
    public void Stop() => _s.Stop();
}
sealed class Agent
{
    public readonly AgentLink Link; public readonly ECDsa Key;
    public volatile LinkState State; public volatile bool SawWrong; public int Refused, NickNo, Byes;
    readonly List<PeerEvent> _ev = new(); readonly List<string?> _nos = new(); public volatile List<Seat> Room = new();
    public List<PeerEvent> Events { get { lock (this) return _ev.ToList(); } }
    public List<string?> Nos { get { lock (this) return _nos.ToList(); } }
    readonly List<Msg> _codes = new(); public List<Msg> Codes { get { lock (this) return _codes.ToList(); } }
    public bool On => State == LinkState.Connected;
    readonly List<ChatLine> _chat = new(), _dm = new(); readonly List<NotifyItem> _n = new();
    public List<ChatLine> Chat { get { lock (this) return _chat.ToList(); } }
    public List<ChatLine> Dm { get { lock (this) return _dm.ToList(); } }
    public List<NotifyItem> Notes { get { lock (this) return _n.ToList(); } }
    public void Clear2(string t) { lock (this) _chat.RemoveAll(c => c.Text == t); }
    public void Clear() { lock (this) _chat.Clear(); }
    public Agent(string name, SetuConfig c, ECDsa? key = null, string? last = null, string? ver = null)
    {
        Key = key ?? ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Link = new AgentLink(c, Key, last, null, _ => { }, () => new Msg { Name = name, Ver = ver, Os = "Win", Mac = "00", Cpu = 1 }, () => new Msg { Cpu = 2 }, _ => { });
        Link.Status = (st, _) => { State = st; if (st == LinkState.WrongConsole) SawWrong = true; };
        Link.Received = m => { lock (this) { if (m.Kind == "code") _codes.Add(m); if (m.Kind == "ack" && !m.Ok) { Refused++; _nos.Add(m.Text); } if (m.Kind == "nick" && !m.Ok) NickNo++; if (m.Kind == "bye") Byes++; if (m.Room != null) Room = m.Room; if (m.Events != null) _ev.AddRange(m.Events); if (m.Chat != null) _chat.AddRange(m.Chat); if (m.Dm != null) _dm.AddRange(m.Dm); if (m.Notify != null) _n.AddRange(m.Notify); } };
        Link.Start();
    }
}

sealed class Svc   // the update service on one PC, with a pretend Windows Installer
{
    readonly string _name; readonly SetuConfig _c; CancellationTokenSource _cts = null!;
    public readonly string Dir = Path.Combine(Host.Dir, "svc-" + Guid.NewGuid().ToString("N"));
    public volatile byte[]? Got; public volatile int Installs; public volatile string? Answer;   // null = never returns, like a real replacement
    public readonly ConcurrentQueue<string> Log = new();
    public Svc(string name, SetuConfig c, string ver) { _name = name; _c = c; Restart(ver); }
    public void Stop() => _cts.Cancel();
    public void Restart(string ver)
    {
        _cts?.Cancel(); _cts = new(); var ct = _cts.Token;
        var u = new UpdateClient(_c, _name, ver, Dir, async (f, stop) => { Got = File.ReadAllBytes(f); Installs++; if (Answer != null) return Answer; try { await Task.Delay(-1, stop); } catch { } return null; }, Log.Enqueue);
        _ = Task.Run(() => u.RunAsync(ct));
    }
}
