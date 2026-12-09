using System;
using System.Collections.Generic;
using System.Linq;

namespace RuSpaceTools
{
    // Commands that ask first and act when the same command is repeated in time. Per caller (an identity, 0 for the
    // Torch console): what the first input was about and until when the repeat counts.
    internal sealed class Confirmations<T>
    {
        private readonly Dictionary<long, (T Target, DateTime Expires)> pending = new Dictionary<long, (T, DateTime)>();
        private readonly IEqualityComparer<T> comparer;
        // the command, for the debug log
        private readonly string command;

        public Confirmations(string command, int seconds, IEqualityComparer<T> comparer = null)
        {
            this.command = command;
            Seconds = seconds;
            this.comparer = comparer ?? EqualityComparer<T>.Default;
        }

        public int Seconds { get; }

        // What the caller was asked about, while the time to repeat has not run out.
        public bool TryGet(long caller, out T target)
        {
            if (pending.TryGetValue(caller, out var request) && DateTime.Now < request.Expires)
            {
                target = request.Target;
                return true;
            }
            target = default;
            return false;
        }

        public bool IsPending(long caller, T target)
        {
            return TryGet(caller, out T asked) && comparer.Equals(asked, target);
        }

        public void Ask(long caller, T target)
        {
            DateTime now = DateTime.Now;
            string previous = "";
            if (pending.TryGetValue(caller, out var old))
                previous = now >= old.Expires ? $", the earlier request expired ({old.Target})" : $", replaces the request for {old.Target}";
            foreach (long expired in pending.Where(p => now >= p.Value.Expires).Select(p => p.Key).ToList())
                pending.Remove(expired);
            pending[caller] = (target, now.AddSeconds(Seconds));
            Debug(caller, $"asked about {target}, waits {Seconds} s{previous}");
        }

        // The request is used up or dropped.
        public void Cancel(long caller)
        {
            if (pending.TryGetValue(caller, out var old))
                Debug(caller, $"request for {old.Target} closed" + (DateTime.Now >= old.Expires ? " (had expired)" : ""));
            pending.Remove(caller);
        }

        // True when this input repeats the caller's earlier one about the same target in time (the request is used up);
        // otherwise the caller is asked about this target and it is false.
        public bool Confirm(long caller, T target)
        {
            if (IsPending(caller, target))
            {
                pending.Remove(caller);
                Debug(caller, $"confirmed {target}");
                return true;
            }
            Ask(caller, target);
            return false;
        }

        public void Clear()
        {
            pending.Clear();
        }

        // TEMPORARY debug (2026-12-04): traces every request, confirmation and expiry while the refactored confirmations
        // settle in. Remove this method and its calls once the commands have run on the server for a while.
        private void Debug(long caller, string text)
        {
            RuSpaceToolsPlugin.Log.Info($"[confirm debug] {command}: {(caller == 0 ? "console" : Players.Name(caller))} {text}");
        }
    }

    // Per identity: until when a player waits before the command works for them again.
    internal sealed class Cooldowns
    {
        private readonly Dictionary<long, DateTime> until = new Dictionary<long, DateTime>();

        // Whole seconds left, rounded up; 0 when the command is available.
        public int SecondsLeft(long identityId)
        {
            return until.TryGetValue(identityId, out DateTime end) && DateTime.Now < end
                ? (int)Math.Ceiling((end - DateTime.Now).TotalSeconds)
                : 0;
        }

        public void Start(long identityId, int seconds)
        {
            if (seconds > 0)
                until[identityId] = DateTime.Now.AddSeconds(seconds);
            else
                until.Remove(identityId);
        }
    }
}
