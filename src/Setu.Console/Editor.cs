using System;
using System.IO;
using System.Linq;
using Setu.Core;
using Setu.Ui;

namespace Setu.ConsoleApp;

// What VS Code sees and does on the console's PC.
sealed partial class ConsoleWindow
{
    EditorHub? _ed;

    void StartEditor()
    {
        _ed = new EditorHub(Path.Combine(_dataDir, "editor-console.json"), a => Dispatcher.InvokeAsync(a), m => _status.Text = m)
        {
            Log = key => Convos.TryGetValue(key, out var c) ? c.View.Lines.ToList() : new()
        };
        _ed.Got = m =>
        {
            if (m.T == "busy") { ToggleBusy(); EditorState(); return; }
            var text = (m.Text ?? "").Trim();
            if (m.T != "send" || m.Key == null || text.Length is 0 or > Protocol.MaxText) return;
            if (m.Key == ChatsWindow.Class ? _srv.ChatOn : _srv.Pcs.ContainsKey(m.Key)) SendText(m.Key, text);
        };
        _ed.Viewed = Seen;
        _ed.SendCode = (key, data) => { if (!_srv.SendCode(key, data)) _ed.Refused(key, "That PC is offline."); };
        _srv.CodeIn = (pc, data) =>
        {
            if (_ed.Code(pc, data) is not { } file) return;
            string who = _srv.Pcs[pc].Disp(_srv.AllowNaming), what = $"{who} wants to share {file} with you. Open VS Code to join.";
            var c = Chat(pc);
            c.View.Info(what); c.Last = what;
            if (!_srv.MyBusy) Toast(c, who, what, () => OpenChat(pc), "Click to open the chat");
            QueueRefresh();
        };
        try { _ed.Start(); } catch (Exception ex) { _status.Text = "VS Code link: " + ex.Message; }
        EditorState();
    }

    void Follow(string key, Convo c)
    {
        c.View.Added = l => _ed?.Line(key, l);
        c.View.Cleared = () => _ed?.Reset(key);
    }

    void EditorState()
    {
        if (_ed == null) return;
        var chats = _srv.Pcs.Values.OrderBy(p => p.Disp(_srv.AllowNaming), StringComparer.OrdinalIgnoreCase).Select(p =>
        {
            bool on = _srv.IsLinked(p);
            string name = p.Disp(_srv.AllowNaming);
            return new EdChat { Key = p.Name, Name = name, Sub = name == p.Name ? "" : p.Name, State = "open", On = on, Busy = LabServer.IsBusy(p), New = Convos.TryGetValue(p.Name, out var c) ? c.New : 0, Can = true, Share = on };
        }).ToList();
        chats.Insert(0, new EdChat { Key = ChatsWindow.Class, Name = "Class chat", Sub = _srv.ChatOn ? "Everyone in the lab" : "Off", State = "open", On = _srv.ChatOn, New = Chat(ChatsWindow.Class).New, Can = _srv.ChatOn });
        _ed.State(new EdMsg { On = true, Busy = _srv.MyBusy, Me = _srv.Sender, Chats = chats });
    }

    async void AddToVsCode()
    {
        _status.Text = "Adding Setu to VS Code...";
        string done = await EditorHub.InstallAsync(Path.Combine(AppContext.BaseDirectory, "setu-vscode.vsix"));
        _status.Text = done;
        System.Windows.MessageBox.Show(done, "Setu");
    }
}
