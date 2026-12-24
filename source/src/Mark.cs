using System;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// A mark that something of this mod's is under way right now, for code further down the same call to see: a patch
    /// on a game method that has to let our own call through, or to hold the game back while we do something.
    ///
    /// One form for all of them: `using (mark.Begin(...)) { ... }`, or for a pair of patches the scope kept as the
    /// prefix's state and ended in the finalizer. Ending puts back what was there before, so one inside another is safe.
    ///
    /// The marks, and what each is for:
    /// - CrewDrones.settling: Settle moves Hammerheads between players and the AI, which locks and unlocks controls, which
    ///   the game answers by calling back in (Unlocked). While it's on, neither Settle nor Unlocked start again.
    /// - CrewDrones.dropping: our own drop of a Hammerhead, which the block on the AI firing a bay someone sits in lets through.
    /// - CrewDrones.losing: the game is killing the pilot of this player's own or just lost Hammerhead, so it doesn't end the
    ///   mission or play the death music for it.
    /// - CrewExit.intoRotor: the body being shot out right now, whose seat fires whatever the speed.
    /// - CrewLaunches.following: this PC launches what the host has launched already, so it doesn't ask the host again.
    /// - CrewPilot.forCrew: the mod acts for a crew member, so it isn't taken for the pilot's own input.
    ///
    /// The same idea in a plain field, because its pair of patches needs its own state as well: CrewTakeover.saving, the
    /// aircraft whose pilot is being killed while a copilot can take over, so the game doesn't give the aircraft up.
    ///
    /// Not marks of this kind, and left as they are: CrewDrones.leaving (which mount turned into an aircraft this frame),
    /// CrewTakeover.Leaving and Settling (aircraft with something pending over several frames), and CrewScore's, which
    /// belong to the paying of a kill.
    /// </summary>
    internal class Mark<T>
    {
        /// <summary>What is marked right now, or the default when nothing is.</summary>
        public T Value { get; private set; } = default!;

        /// <summary>Marks it until the scope ends.</summary>
        public Scope Begin(T value)
        {
            var scope = new Scope(this, Value);
            Value = value;
            return scope;
        }

        internal readonly struct Scope : IDisposable
        {
            private readonly Mark<T>? mark;
            private readonly T before;

            public Scope(Mark<T> mark, T before)
            {
                this.mark = mark;
                this.before = before;
            }

            /// <summary>Back to what it was. A scope that was never begun does nothing.</summary>
            public void Dispose()
            {
                if (mark != null)
                    mark.Value = before;
            }
        }
    }

    /// <summary>A mark that is simply on or off.</summary>
    internal sealed class Mark : Mark<bool>
    {
        public bool On => Value;

        public Scope Begin() => Begin(true);
    }
}
