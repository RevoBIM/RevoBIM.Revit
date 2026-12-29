using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>One Redline at a time. A second start hands its files to the first, which comes forward, and ends.</summary>
    static class OneWindow
    {
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
        [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint process);
        static Mutex? _held;
        // By settings folder, so a trial copy with its own folder never talks to the real one.
        internal static readonly string Name = "RevoBIM.Redline." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + AppInfo.Home.ToLowerInvariant())))[..16];

        /// <summary>True when another Redline took the files.</summary>
        public static bool Pass(string[] files)
        {
            _held = new Mutex(true, Name, out var first); if (first) return false;
            try
            {
                using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly); pipe.Connect(4000);
                if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var id)) AllowSetForegroundWindow((int)id);
                var text = Encoding.UTF8.GetBytes(string.Join("\n", files.Select(Path.GetFullPath))); pipe.Write(text); pipe.Flush(); return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Log.Error("hand over", ex); return false; } // it isn't answering: open a window of our own
        }

        /// <summary>Says something to a part of Redline that is running. False when nobody answers.</summary>
        internal static bool Send(string name, string text, int ms)
        {
            try { using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly); pipe.Connect(ms); if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var id)) AllowSetForegroundWindow((int)id); pipe.Write(Encoding.UTF8.GetBytes(text)); pipe.Flush(); return true; }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { Log.Error("talking to " + name, ex); return false; }
        }

        /// <summary>Opens files in the window that is open, or in a new one.</summary>
        internal static void Hand(string[] files)
        {
            if (Mutex.TryOpenExisting(Name, out var m)) { m.Dispose(); if (Send(Name, string.Join("\n", files), 4000)) return; }
            var i = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false }; foreach (var f in files) i.ArgumentList.Add(f); System.Diagnostics.Process.Start(i)?.Dispose();
        }

        public static void Listen(Action<string[]> got) => Listen(Name, got);

        internal static void Listen(string name, Action<string[]> got) => new Thread(() =>
        {
            while (true)
                try
                {
                    using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly); pipe.WaitForConnection();
                    using var all = new MemoryStream(); pipe.CopyTo(all); got(Encoding.UTF8.GetString(all.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("listening", ex); Thread.Sleep(2000); }
        }) { IsBackground = true, Name = "One window" }.Start();
    }
}
