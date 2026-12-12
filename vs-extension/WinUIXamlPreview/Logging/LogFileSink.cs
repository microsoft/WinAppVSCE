#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace WinUIXamlPreview.Logging
{
    /// <summary>
    /// Non-blocking, multi-process-safe append sink for preview.log. <see cref="Enqueue"/> only queues the line;
    /// a single background thread drains the queue in order and appends each batch with one write.
    /// Every VS instance appends to the same file, so the open/append/rotate step runs under a named mutex keyed
    /// on the path: writers never interleave or lose each other's lines, and rotation can't race another
    /// process's append. A batch that still can't be written (e.g. a third party holds the file exclusively) stays
    /// queued for the next attempt; the backlog is capped, dropping the oldest lines and leaving a marker.
    /// If the mutex can't be opened (e.g. an elevated VS created it first), the sink still writes, just without
    /// cross-process coordination: logging must never throw (SH8/SH9).
    /// </summary>
    internal sealed class LogFileSink : IDisposable
    {
        internal const int DefaultMaxQueued = 10_000;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly int[] RetryDelaysMs = { 10, 30, 80 };

        private readonly string _path;
        private readonly long _maxBytes;
        private readonly int _maxQueued;
        private readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly object _flushGate = new object();
        private readonly object _startGate = new object();
        private readonly Mutex? _fileMutex;
        private string? _mutexNote;
        private Thread? _writer;
        private volatile bool _disposed;
        private int _queued;
        private long _dropped;
        private long _enqueuedSeq;
        private long _doneSeq;

        public LogFileSink(string path, long maxBytes, int maxQueued = DefaultMaxQueued, Func<string, Mutex>? mutexFactory = null)
        {
            _path = path;
            _maxBytes = maxBytes;
            _maxQueued = Math.Max(1, maxQueued);
            try
            {
                _fileMutex = (mutexFactory ?? CreateSharedMutex)(MutexNameFor(path));
            }
            catch (Exception ex)
            {
                _mutexNote = $"[log lock unavailable ({ex.GetType().Name}: {ex.Message}); writing without cross-process coordination]";
            }
        }

        /// <summary>False when the cross-process mutex couldn't be opened, so appends are uncoordinated.</summary>
        public bool Coordinated => _fileMutex != null;

        /// <summary>Called on the writer thread with each newly drained batch (newline-terminated lines).</summary>
        public Action<string>? Mirror { get; set; }

        public string FilePath => _path;

        /// <summary>Lines not yet written (queued or held after a failed write).</summary>
        public int Pending => (int)(Interlocked.Read(ref _enqueuedSeq) - Interlocked.Read(ref _doneSeq));

        /// <summary>Queue a line; never does I/O on the calling thread and never throws.</summary>
        public void Enqueue(string line)
        {
            if (_disposed)
            {
                return;
            }

            EnsureStarted();
            Interlocked.Increment(ref _enqueuedSeq);
            _queue.Enqueue(line);
            if (Interlocked.Increment(ref _queued) > _maxQueued && _queue.TryDequeue(out _))
            {
                Interlocked.Decrement(ref _queued);
                Interlocked.Increment(ref _dropped);
                Interlocked.Increment(ref _doneSeq);
            }

            _signal.Set();
        }

        /// <summary>
        /// Block until every line queued before this call is written (or dropped), up to <paramref name="timeoutMs"/>.
        /// Returns false on timeout, e.g. while the file is held exclusively by another program.
        /// </summary>
        public bool Flush(int timeoutMs = 2000)
        {
            var target = Interlocked.Read(ref _enqueuedSeq);
            if (_writer == null || Interlocked.Read(ref _doneSeq) >= target)
            {
                return Interlocked.Read(ref _doneSeq) >= target;
            }

            _signal.Set();
            var deadline = Environment.TickCount + timeoutMs;
            lock (_flushGate)
            {
                while (Interlocked.Read(ref _doneSeq) < target)
                {
                    var left = deadline - Environment.TickCount;
                    if (left <= 0)
                    {
                        return false;
                    }

                    Monitor.Wait(_flushGate, Math.Min(left, 100));
                }
            }

            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Flush();
            _disposed = true;
            _signal.Set();
        }

        private void EnsureStarted()
        {
            if (_writer != null)
            {
                return;
            }

            lock (_startGate)
            {
                if (_writer != null)
                {
                    return;
                }

                var t = new Thread(WriterLoop) { IsBackground = true, Name = "WinUIXamlPreview log writer" };
                t.Start();
                _writer = t;
            }
        }

        private void WriterLoop()
        {
            var pending = new List<string>();
            var sb = new StringBuilder();
            while (true)
            {
                // Retry a held-back batch periodically; otherwise sleep until a line arrives.
                _signal.WaitOne(pending.Count > 0 ? 500 : Timeout.Infinite);
                try
                {
                    var fresh = 0;
                    sb.Clear();
                    while (_queue.TryDequeue(out var line))
                    {
                        Interlocked.Decrement(ref _queued);
                        pending.Add(line);
                        sb.Append(line).Append(Environment.NewLine);
                        fresh++;
                    }

                    if (fresh > 0)
                    {
                        try { Mirror?.Invoke(sb.ToString()); } catch { }
                    }

                    // Lines held back after a failed write still count toward the cap.
                    var overflow = pending.Count - _maxQueued;
                    if (overflow > 0)
                    {
                        pending.RemoveRange(0, overflow);
                        Interlocked.Add(ref _dropped, overflow);
                        Interlocked.Add(ref _doneSeq, overflow);
                    }

                    if (pending.Count > 0)
                    {
                        var dropped = Interlocked.Read(ref _dropped);
                        sb.Clear();
                        var note = _mutexNote;
                        if (note != null)
                        {
                            sb.Append(note).Append(Environment.NewLine);
                        }

                        if (dropped > 0)
                        {
                            sb.Append($"[{dropped} log lines dropped]").Append(Environment.NewLine);
                        }

                        foreach (var l in pending)
                        {
                            sb.Append(l).Append(Environment.NewLine);
                        }

                        if (TryAppend(Utf8.GetBytes(sb.ToString())))
                        {
                            _mutexNote = null;
                            Interlocked.Add(ref _dropped, -dropped);
                            Interlocked.Add(ref _doneSeq, pending.Count);
                            pending.Clear();
                        }
                    }
                }
                catch
                {
                    // Never let the writer thread die.
                }

                lock (_flushGate)
                {
                    Monitor.PulseAll(_flushGate);
                }

                if (_disposed && pending.Count == 0 && _queue.IsEmpty)
                {
                    return;
                }
            }
        }

        private bool TryAppend(byte[] bytes)
        {
            for (var attempt = 0; ; attempt++)
            {
                if (AppendOnce(bytes))
                {
                    return true;
                }

                if (attempt >= RetryDelaysMs.Length)
                {
                    return false;
                }

                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }

        private bool AppendOnce(byte[] bytes)
        {
            var owned = false;
            if (_fileMutex != null)
            {
                try
                {
                    owned = _fileMutex.WaitOne(2000);
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // the other writer died mid-append; the file itself is still consistent
                }

                if (!owned)
                {
                    return false;
                }
            }

            try
            {
                if (_maxBytes > 0)
                {
                    RotateIfLarge(_path, _maxBytes);
                }

                using (var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Write(bytes, 0, bytes.Length);
                }

                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            finally
            {
                if (owned)
                {
                    _fileMutex!.ReleaseMutex();
                }
            }
        }

        /// <summary>
        /// SH8: an elevated VS's default DACL would lock a non-elevated VS of the same user out of the mutex, so
        /// grant the user (in both tokens) explicitly. A mutex that still can't be opened falls back in the ctor.
        /// </summary>
        private static Mutex CreateSharedMutex(string name)
        {
            const MutexRights rights = MutexRights.Synchronize | MutexRights.Modify;
            try
            {
                return Mutex.OpenExisting(name, rights); // only the rights we use, not the ctor's MUTEX_ALL_ACCESS
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }

            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not SecurityIdentifier user)
            {
                return new Mutex(false, name);
            }

            var security = new MutexSecurity();
            security.AddAccessRule(new MutexAccessRule(user, rights, AccessControlType.Allow));
            return new Mutex(false, name, out _, security);
        }

        /// <summary>
        /// BB-049: when <paramref name="path"/> exceeds <paramref name="maxBytes"/>, move it to <c>name.1.ext</c>
        /// (replacing any previous one), so at most two capped files exist. Call under the file mutex. Never throws.
        /// </summary>
        internal static void RotateIfLarge(string path, long maxBytes)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= maxBytes)
                {
                    return;
                }

                var backup = Path.Combine(
                    Path.GetDirectoryName(path) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(path) + ".1" + Path.GetExtension(path));
                if (File.Exists(backup))
                {
                    File.Delete(backup);
                }

                File.Move(path, backup);
            }
            catch
            {
                // A reader holds it without FileShare.Delete; keep appending and try again next batch.
            }
        }

        internal static string MutexNameFor(string path)
        {
            string full;
            try { full = Path.GetFullPath(path); } catch { full = path; }
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
                return @"Local\WinUIXamlPreview.Log." + BitConverter.ToString(hash, 0, 12).Replace("-", string.Empty);
            }
        }
    }
}
