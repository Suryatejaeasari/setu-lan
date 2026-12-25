using System.Text;
using System.Threading.Channels;

namespace Setu.Core;

// Reads '\n'-terminated lines with a size limit and a timeout.
sealed class LineReader
{
    readonly Stream _s;
    readonly byte[] _buf = new byte[8192];
    int _pos, _len;
    public int Limit = Protocol.MaxLineNew;

    public LineReader(Stream s) => _s = s;

    // null = the other side closed the connection
    public async Task<string?> ReadAsync(int timeoutMs, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        using var line = new MemoryStream();
        while (true)
        {
            if (_pos == _len)
            {
                _len = await _s.ReadAsync(_buf, cts.Token).ConfigureAwait(false);
                _pos = 0;
                if (_len == 0) return null;
            }
            int nl = Array.IndexOf(_buf, (byte)'\n', _pos, _len - _pos);
            int end = nl < 0 ? _len : nl;
            line.Write(_buf, _pos, end - _pos);
            _pos = nl < 0 ? _len : nl + 1;
            if (line.Length > Limit) throw new IOException("packet too large");
            if (nl >= 0) return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
        }
    }
}

// One open encrypted connection with ordered sending.
sealed class Wire
{
    readonly Stream _s;
    readonly Channel<Msg> _out = Channel.CreateUnbounded<Msg>(new UnboundedChannelOptions { SingleReader = true });
    public readonly LineReader Reader;

    public Wire(Stream s)
    {
        _s = s;
        Reader = new LineReader(_s);
    }

    public void Send(Msg m) => _out.Writer.TryWrite(m);

    public async Task WriteNowAsync(Msg m, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(10000);   // a stuck PC must not pile up messages forever
        await _s.WriteAsync(Encoding.UTF8.GetBytes(Protocol.Pack(m) + "\n"), cts.Token).ConfigureAwait(false);
    }

    public async Task WriteLoopAsync(CancellationToken ct)
    {
        await foreach (var m in _out.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            await WriteNowAsync(m, ct).ConfigureAwait(false);
    }
}
