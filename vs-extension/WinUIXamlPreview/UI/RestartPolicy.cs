#nullable enable

using System;

namespace WinUIXamlPreview.UI
{
    /// <summary>
    /// Bounded self-healing after an unexpected surface death. Each recovery spends one attempt; a user Reload, or a
    /// surface that stays up for <see cref="StableUptime"/> after its first frame, refunds the budget. So ordinary
    /// edit-triggered crashes recover indefinitely, while a page that crashes shortly after every paint (or on its
    /// first render, or a broken surface exe) exhausts it instead of restarting forever (BB PC2).
    /// </summary>
    internal sealed class RestartPolicy
    {
        public const int DefaultMaxAttempts = 3;

        public static readonly TimeSpan StableUptime = TimeSpan.FromSeconds(30);

        private readonly Func<DateTime> _clock;
        private DateTime? _renderedSince;

        public RestartPolicy(int maxAttempts = DefaultMaxAttempts, Func<DateTime>? clock = null)
        {
            MaxAttempts = maxAttempts;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public int MaxAttempts { get; }

        public int Attempts { get; private set; }

        public bool Exhausted => Attempts >= MaxAttempts;

        /// <summary>The active surface painted. Its uptime counts from the first frame since the last death.</summary>
        public void OnRendered()
        {
            if (_renderedSince == null)
            {
                _renderedSince = _clock();
            }
        }

        /// <summary>Spends one attempt if any remain. False means give up and show the Reload card.</summary>
        public bool TryBeginRestart()
        {
            if (_renderedSince is DateTime since && _clock() - since >= StableUptime)
            {
                Attempts = 0;
            }

            _renderedSince = null;
            if (Exhausted)
            {
                return false;
            }

            Attempts++;
            return true;
        }

        public void Reset()
        {
            Attempts = 0;
            _renderedSince = null;
        }
    }
}