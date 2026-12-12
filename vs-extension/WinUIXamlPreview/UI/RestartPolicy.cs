#nullable enable

using System;

namespace WinUIXamlPreview.UI
{
    /// <summary>
    /// Bounded self-healing after an unexpected surface death. Each recovery spends one attempt; the budget is
    /// refunded by a user Reload, by the surface staying up for <see cref="StableUptime"/> after its first frame
    /// (checked whenever the budget is read, so it needs no timer), and by a death on a different document than the
    /// one that spent it. So ordinary edit-triggered crashes recover indefinitely and one crashing page can't cost
    /// other documents their auto-restart, while a page that crashes shortly after every paint (or on its first
    /// render, or a broken surface exe) exhausts it instead of restarting forever (BB PC2).
    /// </summary>
    internal sealed class RestartPolicy
    {
        public const int DefaultMaxAttempts = 3;

        public static readonly TimeSpan StableUptime = TimeSpan.FromSeconds(30);

        private readonly Func<DateTime> _clock;
        private DateTime? _renderedSince;
        private string? _path;
        private int _attempts;
        private int _deaths;

        public RestartPolicy(int maxAttempts = DefaultMaxAttempts, Func<DateTime>? clock = null)
        {
            MaxAttempts = maxAttempts;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public int MaxAttempts { get; }

        /// <summary>Restarts spent since the budget was last refunded.</summary>
        public int Attempts => Stable ? 0 : _attempts;

        /// <summary>Unexpected deaths in a row, including one that found the budget spent (shown on the Reload card).</summary>
        public int Deaths => Stable ? 0 : _deaths;

        public bool Exhausted => Attempts >= MaxAttempts;

        private bool Stable => _renderedSince is DateTime since && _clock() - since >= StableUptime;

        /// <summary>The active surface painted. Its uptime counts from the first frame since the last death.</summary>
        public void OnRendered()
        {
            if (_renderedSince == null)
            {
                _renderedSince = _clock();
            }
        }

        /// <summary>
        /// The surface rendering <paramref name="path"/> died: spends one attempt if any remain. False means give up
        /// and show the Reload card.
        /// </summary>
        public bool TryBeginRestart(string? path = null)
        {
            if (Stable || !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase))
            {
                _attempts = 0;
                _deaths = 0;
            }

            _path = path;
            _renderedSince = null;
            _deaths++;
            if (_attempts >= MaxAttempts)
            {
                return false;
            }

            _attempts++;
            return true;
        }

        public void Reset()
        {
            _attempts = 0;
            _deaths = 0;
            _renderedSince = null;
        }
    }
}