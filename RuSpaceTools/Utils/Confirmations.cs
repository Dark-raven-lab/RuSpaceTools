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

        public Confirmations(int seconds, IEqualityComparer<T> comparer = null)
        {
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
            foreach (long expired in pending.Where(p => now >= p.Value.Expires).Select(p => p.Key).ToList())
                pending.Remove(expired);
            pending[caller] = (target, now.AddSeconds(Seconds));
        }

        // The request is used up or dropped.
        public void Cancel(long caller)
        {
            pending.Remove(caller);
        }

        // True when this input repeats the caller's earlier one about the same target in time (the request is used up);
        // otherwise the caller is asked about this target and it is false.
        public bool Confirm(long caller, T target)
        {
            if (IsPending(caller, target))
            {
                pending.Remove(caller);
                return true;
            }
            Ask(caller, target);
            return false;
        }

        public void Clear()
        {
            pending.Clear();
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
