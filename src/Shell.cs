using System;
using System.Diagnostics;

namespace Konbini
{
    /// <summary>Every launch of Explorer or the default browser/app from UI code goes through here.
    /// Tests set OpenOverride so that nothing external is ever started: it receives the target and records it.</summary>
    public static class Shell
    {
        /// <summary>Test switch. When set, nothing is launched; the target (path or URL) is passed here instead.</summary>
        public static Action<string> OpenOverride;

        /// <summary>Opens a file or URL with its default app.</summary>
        public static void Open(string target)
        {
            var o = OpenOverride; if (o != null) { o(target); return; }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }

        /// <summary>Opens a folder in Explorer.</summary>
        public static void OpenFolder(string dir)
        {
            var o = OpenOverride; if (o != null) { o(dir); return; }
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }

        /// <summary>Opens Explorer with a file selected.</summary>
        public static void Reveal(string file)
        {
            var o = OpenOverride; if (o != null) { o(file); return; }
            Process.Start("explorer.exe", "/select,\"" + file + "\"");
        }
    }
}
