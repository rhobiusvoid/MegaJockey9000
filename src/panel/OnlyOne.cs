using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace MegaJockey
{
    /// <summary>One panel runs at a time. Starting it again shows the one that runs, unless
    /// that one is an older version: then it is asked to quit, and the new one takes over.</summary>
    sealed class OnlyOne : IDisposable
    {
        readonly EventWaitHandle show, quit;
        readonly MemoryMappedFile version;
        RegisteredWaitHandle showWait, quitWait; // kept, or they would stop listening one day

        /// <summary>Null if another one runs and stays.</summary>
        public static OnlyOne Start(string name, Version mine, int patience)
        {
            mine = new Version(mine.Major, mine.Minor, mine.Build); // 0.7.2 counts as older than 0.7.2.0
            bool asked = false;
            for (int waited = 0; ; waited += 100)
            {
                bool first;
                EventWaitHandle show;
                try { show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show", out first); }
                catch (UnauthorizedAccessException) { return null; } // one that runs as administrator
                if (first) return new OnlyOne(name, mine, show);
                using (show)
                {
                    if (!asked) asked = Running(name) < mine && Ask(name);
                    if (!asked || waited >= patience) { show.Set(); return null; }
                }
                Thread.Sleep(100);
            }
        }

        OnlyOne(string name, Version mine, EventWaitHandle show)
        {
            this.show = show;
            quit = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Quit"); // the installer uses it too
            version = MemoryMappedFile.CreateOrOpen(name + ".Version", 16);
            using (var v = version.CreateViewAccessor()) { v.Write(0, mine.Major); v.Write(4, mine.Minor); v.Write(8, mine.Build); }
        }

        /// <summary>The version that runs; if it does not say, one that is newer than any.</summary>
        static Version Running(string name)
        {
            try { using (var f = MemoryMappedFile.OpenExisting(name + ".Version")) using (var v = f.CreateViewAccessor()) return new Version(v.ReadInt32(0), v.ReadInt32(4), v.ReadInt32(8)); }
            catch (IOException) { return new Version(int.MaxValue, 0, 0); }
        }

        static bool Ask(string name)
        {
            try { using (var q = EventWaitHandle.OpenExisting(name + ".Quit")) return q.Set(); }
            catch (WaitHandleCannotBeOpenedException) { return false; }
        }

        /// <summary>These are called on another thread.</summary>
        public void Listen(Action showIt, Action quitIt)
        {
            showWait = ThreadPool.RegisterWaitForSingleObject(show, (o, late) => showIt(), null, -1, false);
            quitWait = ThreadPool.RegisterWaitForSingleObject(quit, (o, late) => quitIt(), null, -1, false);
        }

        public void Dispose()
        {
            if (showWait != null) { showWait.Unregister(null); quitWait.Unregister(null); }
            version.Dispose(); quit.Dispose(); show.Dispose();
        }
    }
}
