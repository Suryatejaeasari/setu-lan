using System.Collections.Generic;
using System.IO;
using System.Linq;
using Setu.Core;
using Setu.Ui;

namespace Setu.Agent;

// What VS Code sees and does. It goes through the same methods as the Setu window.
sealed partial class AgentApp
{
    EditorHub? _ed;

    void StartEditor()
    {
        _ed = new EditorHub(Path.Combine(_dataDir, "editor-agent.json"), a => App.Dispatcher.InvokeAsync(a), Log)
        {
            Log = key => Convos.TryGetValue(key, out var c) ? c.View.Lines.ToList() : new()
        };
        _ed.Got = FromEditor;
        _ed.Viewed = key => { Seen(key); Redraw(); };
        _ed.SendCode = (key, data) => { if (!_link.SendCode(key, data)) _ed.Refused(key, "Not sent."); };
        try { _ed.Start(); } catch (System.Exception ex) { Log("VS Code link: " + ex.Message); }
    }

    void Follow(Convo c)
    {
        c.View.Added = l => _ed?.Line(c.Key, l);
        c.View.Cleared = () => _ed?.Reset(c.Key);
    }

    void Redraw() { _win?.Refresh(); EditorState(); }

    public void EditorState()
    {
        if (_ed == null) return;
        bool on = State == LinkState.Connected;
        Seat? SeatOf(string pc) => Room.FirstOrDefault(s => !s.Host && s.Name == pc);
        var cls = Chat(Convo.Class); var host = Chat(Convo.Host);
        bool hostBusy = Room.Any(s => s.Host && s.Busy);
        var chats = new List<EdChat>
        {
            new() { Key = Convo.Class, Name = "Class chat", Sub = ChatOn ? "Everyone in the lab" : "Off right now", State = "open", On = on && ChatOn, New = cls.New, Can = on && ChatOn && AllowReplies },
            new() { Key = Convo.Host, Name = HostName, Sub = hostBusy ? "Busy" : "", State = "open", On = on, Busy = hostBusy, New = host.New, Can = true, Share = on }
        };
        foreach (var c in Convos.Values.Where(c => c.State != "").OrderBy(c => Show(c.Key)))
        {
            var s = SeatOf(c.Key);
            bool there = on && s is { On: true };
            chats.Add(new EdChat { Key = c.Key, Name = Show(c.Key), Sub = c.Key, State = c.State, On = there, Busy = s?.Busy == true, New = c.State == "wants" ? 1 : c.New, Can = c.State == "open", Share = c.State == "open" && there, Report = c.Log.Count > 0 });
        }
        var people = Room.Where(s => !s.Host && s.On && s.Name != MyName && chats.All(c => c.Key != s.Name)).OrderBy(s => s.Show)
            .Select(s => new EdChat { Key = s.Name, Name = s.Show, Sub = s.Name, On = true, Busy = s.Busy, Blocked = Blocked.Contains(s.Name) }).ToList();
        _ed.State(new EdMsg { On = on, Busy = Busy, Peers = PeersOn, Me = MyShow, Chats = chats, People = people });
    }

    void FromEditor(EdMsg m)
    {
        if (m.T == "busy") { ToggleBusy(); return; }
        if (string.IsNullOrEmpty(m.Key)) return;
        string key = m.Key;
        bool student = !key.StartsWith('#');
        var c = Convos.GetValueOrDefault(key);
        switch (m.T)
        {
            case "send":
                var text = (m.Text ?? "").Trim();
                if (text.Length is 0 or > Protocol.MaxText) return;
                if (key == Convo.Class ? ChatOn && AllowReplies : key == Convo.Host || c?.State == "open") SendText(key, text);
                break;
            case "ask" when student && Room.Any(s => s.Name == key): Ask(key, false); break;
            case "accept" when student: Accept(key, false); break;
            case "decline" when c?.State == "wants": Decline(key); break;
            case "end" when c?.State is "asked" or "open": End(key); break;
            case "report" when student && c?.Log.Count > 0: SendReport(key); break;   // VS Code has asked "are you sure"
            case "block" when c?.State is "wants" or "open": Block(key); break;
            case "unblock" when Blocked.Contains(key): Unblock(key); break;
            case "remove" when c?.State == "ended": Remove(key); break;
        }
        Redraw();
    }

    void CodeFrom(string key, string data)
    {
        if (key != Convo.Host && Convos.GetValueOrDefault(key)?.State != "open") return;
        if (_ed?.Code(key, data) is not { } file) return;
        var c = Chat(key);
        string who = key == Convo.Host ? HostName : Show(key), what = $"{who} wants to share {file} with you. Open VS Code to join.";
        c.View.Info(what);
        Tell(c, 0, who, what);
        Redraw();
    }

    async void AddToVsCode()
    {
        ShowToast("Setu", "Adding Setu to VS Code...");
        string done = await EditorHub.InstallAsync(Path.Combine(_root, "setu-vscode.vsix"));
        ShowToast("Setu", done, null, null, 15);
    }
}
