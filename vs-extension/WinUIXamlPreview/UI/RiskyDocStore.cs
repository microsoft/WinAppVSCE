#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace WinUIXamlPreview.UI
{
    /// <summary>
    /// Remembers, across VS sessions, the documents whose edits crashed the preview process. Their edits render on
    /// the warm spare (unparented) instead of in place, so a repeat crash can't freeze VS's input. Entries expire so a
    /// page that has since been fixed goes back to fast in-place edits. Best effort: I/O failures are ignored.
    /// File format: one "<utc ticks>\t<path>" per line.
    /// </summary>
    internal sealed class RiskyDocStore
    {
        // Short: a page that has since been fixed should go back to fast in-place edits soon (BB-048).
        internal static readonly TimeSpan Expiry = TimeSpan.FromDays(2);
        internal const int MaxEntries = 200;

        public static readonly RiskyDocStore Shared = new RiskyDocStore(DefaultFile());

        private readonly string? _file;
        private readonly Func<DateTime> _utcNow;
        private readonly object _gate = new object();
        private Dictionary<string, DateTime>? _entries;
        // Entries added this session, kept so they still count when the file can't be read (PC9).
        private readonly Dictionary<string, DateTime> _local = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public RiskyDocStore(string? file, Func<DateTime>? utcNow = null)
        {
            _file = file;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public bool Contains(string path)
        {
            lock (_gate)
            {
                if (_entries == null)
                {
                    // A failed read is not cached: the next call retries (PC9).
                    var disk = Read();
                    if (disk != null)
                    {
                        _entries = Merge(disk);
                    }
                }

                var entries = _entries ?? _local;
                return entries.TryGetValue(path, out var at) && !Expired(at);
            }
        }

        /// <summary>Forgets every entry (integration tests start each case from a clean slate).</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _entries = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                _local.Clear();
                if (_file != null)
                {
                    try { File.Delete(_file); } catch { }
                }
            }
        }

        public void Add(string path)
        {
            lock (_gate)
            {
                _local[path] = _utcNow();

                // Re-read so another VS instance's entries aren't dropped by this write. If the file exists but
                // can't be read, writing now would replace it with only this session's entries, so skip the write.
                var disk = Read();
                if (disk == null)
                {
                    if (_entries != null)
                    {
                        _entries[path] = _local[path];
                    }
                    return;
                }

                var entries = Merge(disk);
                foreach (var stale in entries.OrderByDescending(e => e.Value).Skip(MaxEntries).Select(e => e.Key).ToList())
                {
                    entries.Remove(stale);
                }

                _entries = entries;
                Write(entries);
            }
        }

        private Dictionary<string, DateTime> Merge(Dictionary<string, DateTime> disk)
        {
            foreach (var e in _local)
            {
                if (!disk.TryGetValue(e.Key, out var at) || at < e.Value)
                {
                    disk[e.Key] = e.Value;
                }
            }

            return disk;
        }

        private bool Expired(DateTime at) => _utcNow() - at > Expiry;

        /// <summary>The unexpired entries on disk (empty when there is no file), or null when the file can't be read.</summary>
        private Dictionary<string, DateTime>? Read()
        {
            var entries = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (_file == null)
            {
                return entries;
            }

            string[] lines;
            try
            {
                lines = ReadAllLinesShared(_file);
            }
            catch (FileNotFoundException)
            {
                return entries;
            }
            catch (DirectoryNotFoundException)
            {
                return entries;
            }
            catch
            {
                return null;
            }

            foreach (var line in lines)
            {
                var tab = line.IndexOf('\t');
                if (tab <= 0
                    || !long.TryParse(line.Substring(0, tab), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
                    || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                {
                    continue;
                }

                var at = new DateTime(ticks, DateTimeKind.Utc);
                var path = line.Substring(tab + 1);
                if (path.Length > 0 && !Expired(at))
                {
                    entries[path] = at;
                }
            }

            return entries;
        }

        // A writer mid-replace (or another reader) may hold the file briefly; retry a few times before giving up.
        private static string[] ReadAllLinesShared(string file)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                    {
                        var lines = new List<string>();
                        string? line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            lines.Add(line);
                        }

                        return lines.ToArray();
                    }
                }
                catch (IOException ex) when (attempt < 2 && !(ex is FileNotFoundException) && !(ex is DirectoryNotFoundException))
                {
                    System.Threading.Thread.Sleep(25);
                }
            }
        }

        private void Write(Dictionary<string, DateTime> entries)
        {
            if (_file == null)
            {
                return;
            }

            var tmp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllLines(tmp, entries.Select(e => e.Value.Ticks.ToString(CultureInfo.InvariantCulture) + "\t" + e.Key));
                if (File.Exists(_file))
                {
                    File.Replace(tmp, _file, null);
                }
                else
                {
                    File.Move(tmp, _file);
                }
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        private static string? DefaultFile()
        {
            try
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WinUIXamlPreview",
                    "risky-docs.txt");
            }
            catch
            {
                return null;
            }
        }
    }
}
