#nullable enable

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace WinUIXamlPreview.Logging
{
    /// <summary>
    /// Lightweight logger that writes to a dedicated Output pane ("WinUI XAML Preview"), to the
    /// debugger, AND to a rolling log file on disk. The file sink is critical for debugging in
    /// constrained environments (VMs / RDP) where reading the Output pane in the live VS UI is
    /// impractical — the file can be read out-of-band while VS keeps running. <see cref="Write"/> only
    /// queues: <see cref="LogFileSink"/> writes batches on a background thread, and the Output pane gets one
    /// JoinableTaskFactory hop per batch. Safe to call from any thread.
    /// </summary>
    internal static class Log
    {
        private static volatile IVsOutputWindowPane? _pane;

        /// <summary>
        /// Absolute path of the on-disk log. Exposed so the package can echo it at startup, making
        /// the file trivial to locate: <c>%LOCALAPPDATA%\WinUIXamlPreview\preview.log</c>.
        /// </summary>
        public static readonly string LogFilePath = BuildLogFilePath();

        private static string BuildLogFilePath()
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WinUIXamlPreview");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "preview.log");
            }
            catch
            {
                try { return Path.Combine(Path.GetTempPath(), "WinUIXamlPreview.preview.log"); }
                catch { return "WinUIXamlPreview.preview.log"; }
            }
        }

        /// <summary>BB-049: cap the log so it can't grow forever (it holds user paths).</summary>
        internal const long MaxLogBytes = 5L * 1024 * 1024;

        // SH8/SH9: file I/O happens on one background writer, serialized across VS instances by a named mutex.
        private static readonly LogFileSink Sink = CreateSink();

        // Output-pane text waiting for the next UI-thread hop; one hop drains everything queued so far.
        private static readonly ConcurrentQueue<string> PaneQueue = new ConcurrentQueue<string>();
        private static int _paneHopScheduled;

        // SH8/SH9: a static initializer that throws would make every Log call throw TypeInitializationException, so
        // nothing here may throw. LogFileSink already falls back to uncoordinated writes when its mutex is unusable.
        private static LogFileSink CreateSink()
        {
            LogFileSink sink;
            try
            {
                sink = new LogFileSink(LogFilePath, MaxLogBytes) { Mirror = MirrorToPane };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[WinUIXamlPreview] Log sink failed; writing uncoordinated: " + ex);
                sink = new LogFileSink(LogFilePath, MaxLogBytes, mutexFactory: _ => throw ex) { Mirror = MirrorToPane };
            }

            try { AppDomain.CurrentDomain.ProcessExit += (_, __) => sink.Flush(1000); } catch { }
            return sink;
        }

        public static async Task InitializeAsync(IAsyncServiceProvider services)
        {
            // Start every VS session with a clear marker so stale content is never confusing.
            Sink.Enqueue($"===== WinUI XAML Preview session start (pid {System.Diagnostics.Process.GetCurrentProcess().Id}) =====");
            Sink.Enqueue($"log file: {LogFilePath}");

            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (await services.GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow outputWindow)
                {
                    var guid = PackageGuids.OutputPaneGuid;
                    outputWindow.CreatePane(ref guid, "WinUI XAML Preview", 1, 1);
                    outputWindow.GetPane(ref guid, out var pane);
                    _pane = pane;
                }
            }
            catch (Exception ex)
            {
                Sink.Enqueue("Log init (output pane) failed: " + ex);
                System.Diagnostics.Debug.WriteLine("[WinUIXamlPreview] Log init failed: " + ex);
            }
        }

        /// <summary>Queue a line for the file and Output pane. Never blocks on I/O or the UI thread.</summary>
        public static void Write(string message)
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            System.Diagnostics.Debug.WriteLine("[WinUIXamlPreview] " + line);
            Sink.Enqueue(line);
        }

        /// <summary>
        /// Wait until everything logged so far is on disk (up to <paramref name="timeoutMs"/>). Call before reading
        /// preview.log in-process and on package dispose.
        /// </summary>
        public static bool Flush(int timeoutMs = 2000) => Sink.Flush(timeoutMs);

        // Runs on the log writer thread, once per drained batch.
        private static void MirrorToPane(string text)
        {
            var pane = _pane;
            if (pane == null)
            {
                return;
            }

            PaneQueue.Enqueue(text);
            if (Interlocked.Exchange(ref _paneHopScheduled, 1) != 0)
            {
                return;
            }

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Interlocked.Exchange(ref _paneHopScheduled, 0);
                    var sb = new StringBuilder();
                    while (PaneQueue.TryDequeue(out var chunk))
                    {
                        sb.Append(chunk);
                    }

                    if (sb.Length > 0)
                    {
                        pane.OutputStringThreadSafe(sb.ToString());
                    }
                }
                catch
                {
                    // VS shutting down; the file still has the lines.
                    Interlocked.Exchange(ref _paneHopScheduled, 0);
                }
            }).FileAndForget("winuixamlpreview/log-pane");
        }
    }
}
