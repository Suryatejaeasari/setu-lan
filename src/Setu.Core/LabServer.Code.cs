namespace Setu.Core;

// Live code sharing between VS Code windows. The console passes it on without reading or
// keeping it. Students can share only inside a chat that both accepted.
public sealed partial class LabServer
{
    public Action<string, string>? CodeIn;    // PC, data: meant for the console's own VS Code

    void PassCode(Conn c, Msg m)
    {
        string? why = null;
        if (m.Text == null || m.To == null) return;
        if (!c.Session.MayCode(m.Text.Length)) why = "Too much at once.";
        else if (c.Pc!.Active != c.Session) why = "Another user is active on this PC.";
        else if (m.To == Protocol.HostKey) { CodeIn?.Invoke(c.Pc.Name, m.Text); return; }
        else
        {
            var to = Pcs.TryGetValue(m.To, out var pc) ? pc.Active : null;
            if (to == null || !_peers.Any(p => p.Open && p.Has(c.Session) && p.Has(to))) why = "There is no open chat with that PC.";
            else if (to.Link is Conn t) { t.Wire.Send(new Msg { Kind = "code", To = c.Pc.Name, Text = m.Text }); return; }
            else why = "That PC is offline.";
        }
        c.Wire.Send(new Msg { Kind = "ack", Ok = false, What = "code", To = m.To, Text = why });
    }

    public bool SendCode(string machine, string data)
    {
        if (!Protocol.CodeFits(data) || !Pcs.TryGetValue(machine, out var pc) || pc.Active?.Link is not Conn c) return false;
        c.Wire.Send(new Msg { Kind = "code", To = Protocol.HostKey, Text = data });
        return true;
    }
}
