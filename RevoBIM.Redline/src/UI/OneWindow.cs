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
        static readonly string Name = "RevoBIM.Redline." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + AppInfo.Home.ToLowerInvariant())))[..16];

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

        public static void Listen(Action<string[]> got) => new Thread(() =>
        {
            while (true)
                try
                {
                    using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly); pipe.WaitForConnection();
                    using var all = new MemoryStream(); pipe.CopyTo(all); got(Encoding.UTF8.GetString(all.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("listening", ex); Thread.Sleep(2000); }
        }) { IsBackground = true, Name = "One window" }.Start();
    }
}
