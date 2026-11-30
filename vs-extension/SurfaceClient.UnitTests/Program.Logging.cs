#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using WinUIXamlPreview.Logging;

namespace WinUIXamlPreview.UnitTests;

// SH8/SH9: preview.log is shared by every VS instance and written off the calling thread.
internal static partial class Program
{
    private const string LogWriterChildArg = "--log-writer";

    /// <summary>Child-process mode: append <c>count</c> tagged lines to <c>path</c> through a sink, then flush.</summary>
    private static int LogWriterChild(string path, string tag, int count)
    {
        var sink = new LogFileSink(path, 0);
        for (var i = 0; i < count; i++)
        {
            sink.Enqueue($"{tag} {i:D5} {new string('x', 40)}");
        }

        return sink.Flush(30_000) ? 0 : 2;
    }

    private static void LoggingTests()
    {
        var dir = Path.Combine(s_root, "log");
        Directory.CreateDirectory(dir);

        // Two other processes and this one append to the same file at once: every line lands, intact and in order.
        {
            var path = Path.Combine(dir, "multi.log");
            const int n = 3000;
            var exe = Process.GetCurrentProcess().MainModule!.FileName;
            var children = new[] { "A", "B" }.Select(tag => Process.Start(new ProcessStartInfo(exe, $"{LogWriterChildArg} \"{path}\" {tag} {n}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!).ToList();

            var sink = new LogFileSink(path, 0);
            for (var i = 0; i < n; i++)
            {
                sink.Enqueue($"C {i:D5} {new string('x', 40)}");
            }

            Check("multi-process: own lines flushed", sink.Flush(30_000));
            foreach (var c in children)
            {
                var exited = c.WaitForExit(60_000);
                Check("multi-process: child wrote and flushed", exited && c.ExitCode == 0, exited ? $"exit {c.ExitCode}" : "timeout");
            }

            var lines = ReadShared(path);
            Eq("multi-process: no lines lost", 3 * n, lines.Count);
            foreach (var tag in new[] { "A", "B", "C" })
            {
                var mine = lines.Where(l => l.StartsWith(tag + " ", StringComparison.Ordinal)).ToList();
                var expected = Enumerable.Range(0, n).Select(i => $"{tag} {i:D5} {new string('x', 40)}");
                Check($"multi-process: writer {tag} complete, intact and in order", mine.SequenceEqual(expected), $"{mine.Count} lines");
            }
        }

        // Another program tailing the file (FileShare.ReadWrite) doesn't block or lose anything.
        {
            var path = Path.Combine(dir, "tailed.log");
            File.WriteAllText(path, string.Empty);
            using var tail = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var a = new LogFileSink(path, 0);
            var b = new LogFileSink(path, 0);
            var ta = new Thread(() => { for (var i = 0; i < 1000; i++) a.Enqueue("a" + i); });
            var tb = new Thread(() => { for (var i = 0; i < 1000; i++) b.Enqueue("b" + i); });
            ta.Start(); tb.Start(); ta.Join(); tb.Join();
            Check("held open by a reader: flushed", a.Flush(10_000) && b.Flush(10_000));
            Eq("held open by a reader: all lines from both sinks", 2000, ReadShared(path).Count);
        }

        // An exclusive lock: Enqueue still returns at once, lines wait instead of being dropped, and land once it's released.
        {
            var path = Path.Combine(dir, "locked.log");
            var sink = new LogFileSink(path, 0);
            List<string> lines;
            using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < 500; i++)
                {
                    sink.Enqueue("locked " + i);
                }

                sw.Stop();
                Check("locked: Enqueue does no I/O on the caller", sw.ElapsedMilliseconds < 200, $"{sw.ElapsedMilliseconds} ms for 500 lines");
                Thread.Sleep(300);
                Check("locked: lines are held, not dropped", sink.Pending == 500, $"pending {sink.Pending}");
                Check("locked: Flush times out instead of hanging", !sink.Flush(200));
            }

            Check("unlocked: Flush completes", sink.Flush(10_000));
            lines = ReadShared(path);
            Check("unlocked: every held line written in order",
                lines.SequenceEqual(Enumerable.Range(0, 500).Select(i => "locked " + i)), $"{lines.Count} lines");
        }

        // The backlog is bounded: the oldest lines go, with a marker saying how many.
        {
            var path = Path.Combine(dir, "bounded.log");
            var sink = new LogFileSink(path, 0, maxQueued: 50);
            using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                for (var i = 0; i < 200; i++)
                {
                    sink.Enqueue("b " + i);
                }

                Thread.Sleep(800);
                Check("bounded: backlog capped", sink.Pending <= 50, $"pending {sink.Pending}");
            }

            Check("bounded: Flush completes", sink.Flush(10_000));
            var lines = ReadShared(path);
            Eq("bounded: marker counts the dropped lines", "[150 log lines dropped]", lines.FirstOrDefault());
            Check("bounded: newest lines kept in order",
                lines.Skip(1).SequenceEqual(Enumerable.Range(150, 50).Select(i => "b " + i)), $"{lines.Count} lines");
        }

        // Rotation runs under the shared lock, so the current file stays bounded and nothing written after it is lost.
        {
            var path = Path.Combine(dir, "rot.log");
            var a = new LogFileSink(path, 4096);
            var b = new LogFileSink(path, 4096);
            for (var i = 0; i < 300; i++)
            {
                a.Enqueue($"a {i:D4} {new string('y', 30)}");
                b.Enqueue($"b {i:D4} {new string('y', 30)}");
                if (i % 20 == 0)
                {
                    a.Flush(); b.Flush();
                }
            }

            Check("rotation: flushed", a.Flush(10_000) && b.Flush(10_000));
            var backup = Path.Combine(dir, "rot.1.log");
            Check("rotation: rotated to .1", File.Exists(backup));
            var lines = ReadShared(path).Concat(ReadShared(backup)).ToList();
            Check("rotation: current file bounded", new FileInfo(path).Length <= 4096 + 2 * 21 * 39, $"{new FileInfo(path).Length} bytes");
            Check("rotation: last lines of both writers present",
                lines.Contains($"a 0299 {new string('y', 30)}") && lines.Contains($"b 0299 {new string('y', 30)}"));
            Check("rotation: every line intact", lines.All(l => l.Length == 37), "torn line");
        }

        Check("mutex name is stable and case-insensitive",
            LogFileSink.MutexNameFor(@"C:\X\preview.log") == LogFileSink.MutexNameFor(@"c:\x\PREVIEW.LOG")
            && LogFileSink.MutexNameFor(@"C:\X\preview.log") != LogFileSink.MutexNameFor(@"C:\Y\preview.log"));

        // SH8/SH9: a mutex this process can't open (as when an elevated VS created it) must not make logging throw.
        {
            var path = Path.Combine(dir, "nolock.log");
            LogFileSink? sink = null;
            Check("mutex factory throws: ctor doesn't",
                Try(() => sink = new LogFileSink(path, 0, mutexFactory: _ => throw new UnauthorizedAccessException("denied"))));
            Check("mutex factory throws: uncoordinated", sink != null && !sink.Coordinated);
            sink?.Enqueue("one");
            sink?.Enqueue("two");
            Check("mutex factory throws: flushed", sink?.Flush(10_000) == true);
            var lines = ReadShared(path);
            Check("mutex factory throws: lines still written after a note",
                lines.Count == 3 && lines[0].StartsWith("[log lock unavailable (UnauthorizedAccessException", StringComparison.Ordinal)
                && lines.Skip(1).SequenceEqual(new[] { "one", "two" }), string.Join(" | ", lines));
        }

        {
            var path = Path.Combine(dir, "denied.log");
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var security = new System.Security.AccessControl.MutexSecurity();
            security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
                me, System.Security.AccessControl.MutexRights.ReadPermissions, System.Security.AccessControl.AccessControlType.Allow));
            using var foreign = new Mutex(false, LogFileSink.MutexNameFor(path), out var created, security);
            Check("denied: test mutex created first", created);
            LogFileSink? sink = null;
            Check("denied: ctor doesn't throw on a mutex it can't open", Try(() => sink = new LogFileSink(path, 0)));
            Check("denied: falls back to uncoordinated", sink != null && !sink.Coordinated);
            sink?.Enqueue("still logged");
            Check("denied: flushed", sink?.Flush(10_000) == true);
            Check("denied: line written", ReadShared(path).LastOrDefault() == "still logged");
        }

        Check("default: an openable mutex coordinates", new LogFileSink(Path.Combine(dir, "ok.log"), 0).Coordinated);
    }

    private static bool Try(Action a)
    {
        try { a(); return true; }
        catch (Exception ex) { Console.WriteLine("    threw " + ex.GetType().Name + ": " + ex.Message); return false; }
    }

    private static List<string> ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8);
        var lines = new List<string>();
        string? line;
        while ((line = r.ReadLine()) != null)
        {
            lines.Add(line);
        }

        return lines;
    }
}
