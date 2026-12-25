using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Setu.Core;

// Makes the installer for the lab PCs of THIS console.
// The Setu-Agent.msi that comes with the console is the same for everybody and refuses to
// install. This writes the console's public identity and address into a copy of it, so each
// lab trusts only its own console. Nothing secret goes in.
public static class LabInstaller
{
    public static void Make(string original, string target, string pin, string? address)
    {
        if (pin.Length != 64 || !pin.All(Uri.IsHexDigit)) throw new ArgumentException("not a console identity");
        address = (address ?? "").Trim();
        if (address != "" && !IsAddress(address)) throw new ArgumentException("not an address: " + address);

        // Same content, same codes. Different content must have different ones, or Windows
        // would think that it is already installed.
        string from;
        using (var f = File.OpenRead(original)) from = Convert.ToHexString(SHA256.HashData(f)) + "\n" + pin + "\n" + address;
        string tmp = target + ".tmp";
        File.Copy(original, tmp, true);
        File.SetAttributes(tmp, FileAttributes.Normal);
        try
        {
            Check(MsiOpenDatabase(tmp, (IntPtr)1, out uint db), "open");   // 1 = changes are kept only after a commit
            try
            {
                Run(db, $"UPDATE `Property` SET `Value`='{Code("product", from)}' WHERE `Property`='ProductCode'");
                Run(db, $"INSERT INTO `Property` (`Property`,`Value`) VALUES ('SETUPIN','{pin.ToUpperInvariant()}')");
                if (address != "") Run(db, $"INSERT INTO `Property` (`Property`,`Value`) VALUES ('SETUADDRESS','{address}')");
                Check(MsiGetSummaryInformation(db, null, 1, out uint info), "summary");
                try
                {
                    Check(MsiSummaryInfoSetProperty(info, 9, 30, 0, IntPtr.Zero, Code("package", from)), "package code");
                    Check(MsiSummaryInfoPersist(info), "summary");
                }
                finally { MsiCloseHandle(info); }
                Check(MsiDatabaseCommit(db), "save");
            }
            finally { MsiCloseHandle(db); }
            File.Move(tmp, target, true);
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
    }

    // An IPv4 address or a computer name. Only these characters may reach the installer.
    public static bool IsAddress(string s)
        => s.Length is > 0 and <= 253 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') &&
           (!s.All(c => char.IsAsciiDigit(c) || c == '.') || s.Split('.').Length == 4 && IPAddress.TryParse(s, out _));

    // The address of this PC on the lab network. A guess: the network with a gateway comes
    // first, and the adapters of virtual machines last. "" when there is none.
    public static string MyAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(n => (Net: n, Ip: n.GetIPProperties()))
                .SelectMany(x => x.Ip.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                    .Select(a => (Address: a.Address.ToString(), Rank:
                        (x.Ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) ? 0 : 4)
                        + (new[] { "virtual", "vmware", "hyper-v", "vpn" }.Any(w => x.Net.Description.Contains(w, StringComparison.OrdinalIgnoreCase)) ? 2 : 0)
                        + (x.Net.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1))))
                .OrderBy(x => x.Rank).Select(x => x.Address).FirstOrDefault() ?? "";
        }
        catch (NetworkInformationException) { return ""; }
    }

    static string Code(string what, string from)
        => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("setu " + what + "\n" + from)).AsSpan(0, 16)).ToString("B").ToUpperInvariant();

    static void Run(uint db, string sql)
    {
        Check(MsiDatabaseOpenView(db, sql, out uint view), "read");
        try { Check(MsiViewExecute(view, 0), "write"); MsiViewClose(view); }
        finally { MsiCloseHandle(view); }
    }

    static void Check(uint error, string step)
    {
        if (error != 0) throw new IOException($"Windows Installer could not {step} the file (error {error})");
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")] static extern uint MsiOpenDatabase(string path, IntPtr mode, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiDatabaseOpenViewW")] static extern uint MsiDatabaseOpenView(uint db, string sql, out uint view);
    [DllImport("msi.dll")] static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] static extern uint MsiViewClose(uint view);
    [DllImport("msi.dll")] static extern uint MsiDatabaseCommit(uint db);
    [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint handle);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetSummaryInformationW")] static extern uint MsiGetSummaryInformation(uint db, string? path, uint changes, out uint info);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiSummaryInfoSetPropertyW")] static extern uint MsiSummaryInfoSetProperty(uint info, uint property, uint type, int number, IntPtr time, string text);
    [DllImport("msi.dll")] static extern uint MsiSummaryInfoPersist(uint info);
}
