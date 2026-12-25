using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Setu.Core;

// "Where is the console?" over UDP broadcast, on the same port number as TCP.
//   agent   -> everyone : SETU?1 <random>
//   console -> agent    : SETU!1 <same random>
// The answer is only a hint about the address. Anyone could answer, so the TLS identity
// check that follows decides whether it really is the console.
static class Discovery
{
    const string Ask = "SETU?1 ", Answer = "SETU!1 ";

    public static async Task AnswerAsync(int port, Action<string> log, CancellationToken ct)
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { s.Bind(new IPEndPoint(IPAddress.Any, port)); }
        catch (SocketException ex) { log("discovery is off, UDP port in use: " + ex.Message); return; }
        var buf = new byte[128];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await s.ReceiveFromAsync(buf, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct).ConfigureAwait(false);
                string q = Encoding.ASCII.GetString(buf, 0, r.ReceivedBytes);
                // same size in and out, so this cannot be abused to amplify traffic
                if (q.Length == Ask.Length + 32 && q.StartsWith(Ask, StringComparison.Ordinal) && q.AsSpan(Ask.Length).IndexOfAnyExcept("0123456789ABCDEF") < 0)
                    await s.SendToAsync(Encoding.ASCII.GetBytes(Answer + q[Ask.Length..]), SocketFlags.None, r.RemoteEndPoint, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (SocketException) { }   // oversized packet, or the asker has gone away
        }
    }

    // Addresses that answered within a second, from every network this PC is on.
    public static async Task<List<string>> FindAsync(int port, CancellationToken ct)
    {
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(1000);
        var nets = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).ToList();
        var found = await Task.WhenAll(nets.Select(a => AskAsync(a, port, nonce, cts.Token))).ConfigureAwait(false);
        return found.SelectMany(x => x).Distinct().Take(5).ToList();
    }

    static async Task<List<string>> AskAsync(UnicastIPAddressInformation me, int port, string nonce, CancellationToken ct)
    {
        var found = new List<string>();
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
            s.Bind(new IPEndPoint(me.Address, 0));
            byte[] ip = me.Address.GetAddressBytes(), mask = me.IPv4Mask.GetAddressBytes();
            var all = new IPAddress(ip.Zip(mask, (i, m) => (byte)(i | ~m)).ToArray());
            var q = Encoding.ASCII.GetBytes(Ask + nonce);
            await s.SendToAsync(q, SocketFlags.None, new IPEndPoint(all, port), ct).ConfigureAwait(false);
            var buf = new byte[128];
            while (found.Count < 5)
            {
                var r = await s.ReceiveFromAsync(buf, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct).ConfigureAwait(false);
                if (Encoding.ASCII.GetString(buf, 0, r.ReceivedBytes) == Answer + nonce)
                    found.Add(((IPEndPoint)r.RemoteEndPoint).Address.ToString());
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        return found;
    }
}
