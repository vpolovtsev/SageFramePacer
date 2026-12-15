// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.Diagnostics;
using System.Threading;

namespace SageFramePacer
{
    // Deadlines are in QPC ticks. Carry division remainders so even 59/144/165 Hz
    // accumulate exactly one second of delay over a second's worth of frames.
    internal sealed class FrameSchedule
    {
        readonly int cap;
        readonly long period, fraction;
        long remainder;
        public long Deadline { get; private set; }

        public FrameSchedule(int fps, long frequency)
        {
            if (fps == FrameRate.Unlimited) return;
            if (fps < FrameRate.Min || fps > FrameRate.Max || frequency < fps)
                throw new ArgumentOutOfRangeException("fps");
            cap = fps;
            period = frequency / fps;
            fraction = frequency % fps;
        }

        public void Advance(long now)
        {
            if (cap == FrameRate.Unlimited) return;
            // Don't accumulate a debt on a loading screen or on a GPU-bound frame.
            if (Deadline == 0 || now - Deadline >= period)
            {
                Deadline = now;
                remainder = 0;
            }
            Deadline += period;
            remainder += fraction;
            if (remainder >= cap) { ++Deadline; remainder -= cap; }
        }

        public long Wait()
        {
            long now = Stopwatch.GetTimestamp();
            if (cap == FrameRate.Unlimited) return now;
            while (now < Deadline)
            {
                long ms = (Deadline - now) * 1000 / Stopwatch.Frequency;
                if (ms > 1) Thread.Sleep((int)ms - 1);
                else Thread.SpinWait(16);
                now = Stopwatch.GetTimestamp();
            }
            Advance(now);
            return now;
        }
    }

    // Advance visual time by time actually spent rendering, including partial
    // milliseconds. A long load or a suspend must not turn into one huge step.
    internal sealed class VisualClock
    {
        readonly long frequency;
        long previous, partialMs;
        bool started;
        public int Milliseconds { get; private set; }
        public double Seconds { get; private set; }

        public VisualClock(long frequency) { this.frequency = frequency; }

        public void Advance(long now)
        {
            long delta = started ? now - previous : 0;
            started = true;
            previous = now;
            if (delta < 0 || delta > frequency / 4) delta = 0;
            delta = Math.Min(delta, frequency / 15);
            Seconds = (double)delta / frequency;
            partialMs += delta * 1000;
            Milliseconds = (int)(partialMs / frequency);
            partialMs %= frequency;
        }
    }

    // A few legacy timers store a duration in *rendered frames*. For those
    // sites only, estimate the rate of real draws over a short window. Never
    // feed this estimate to the scheduler or use it to scale absolute clocks.
    internal sealed class DrawRate
    {
        readonly int cap;
        readonly long frequency;
        long baseline;
        int frames;
        public int Rate { get; private set; }

        public DrawRate(int cap, long frequency)
        {
            this.cap = cap;
            this.frequency = frequency;
            Rate = cap == 0 ? 240 : cap;
        }

        public void Observe(long now)
        {
            long span = now - baseline;
            if (baseline == 0 || span > frequency / 2 || span < 0)
            {
                baseline = now;
                frames = 0;
                return;
            }
            ++frames;
            if (span * 4 < frequency) return;
            int actual = (int)((frames * frequency + span / 2) / span);
            if (cap != 0 && actual >= cap * 97 / 100) actual = cap;
            Rate = Math.Max(30, Math.Min(actual, 10000));
            baseline = now;
            frames = 0;
        }
    }

    // Art assets count in thirtieths of a second. Derive absolute frames
    // from the pausable in-game clock, so dropped and sub-ms draws are safe.
    internal sealed class ArtClock
    {
        public int Frame { get; private set; }
        public int Ceiling { get; private set; }
        public bool Changed { get; private set; }

        public void Update(uint ms)
        {
            long units = (long)ms * 30;
            int current = (int)(units / 1000);
            Changed = Frame != current;
            Frame = current;
            Ceiling = (int)((units + 999) / 1000);
        }
    }
}
