using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Setu.Update;

// Starts a program for every signed-in user, with that user's own rights and never the service's.
static class Sessions
{
    public static List<string> Start(string exe, string args)
    {
        var log = new List<string>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var list, out int count)) throw new Win32Exception();
        try
        {
            for (int i = 0; i < count; i++)
            {
                var s = Marshal.PtrToStructure<SessionInfo>(list + i * Marshal.SizeOf<SessionInfo>());
                if (s.Id == 0 || !WTSQueryUserToken(s.Id, out var user)) continue;   // nobody is signed in there
                IntPtr env = IntPtr.Zero;
                try
                {
                    if (!CreateEnvironmentBlock(out env, user, false)) throw new Win32Exception();
                    var si = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
                    var cmd = $"\"{exe}\" {args}\0".ToCharArray();   // Windows may write into this
                    if (!CreateProcessAsUser(user, exe, cmd, IntPtr.Zero, IntPtr.Zero, false, UnicodeEnvironment, env, Path.GetDirectoryName(exe), ref si, out var pi)) throw new Win32Exception();
                    CloseHandle(pi.Process); CloseHandle(pi.Thread);
                    log.Add($"started the agent in session {s.Id}");
                }
                catch (Win32Exception ex) { log.Add($"session {s.Id}: {ex.Message}"); }
                finally { if (env != IntPtr.Zero) DestroyEnvironmentBlock(env); CloseHandle(user); }
            }
        }
        finally { WTSFreeMemory(list); }
        return log;
    }

    const uint UnicodeEnvironment = 0x400;

    [StructLayout(LayoutKind.Sequential)]
    struct SessionInfo { public int Id; public IntPtr Station; public int State; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size; public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public short Show, Reserved2Size; public IntPtr Reserved2, In, Out, Err;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
    static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr list, out int count);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQueryUserToken(int session, out IntPtr token);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr token, string app, [In, Out] char[] cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref StartupInfo si, out ProcessInfo pi);
}
