// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace SageFramePacer
{
    internal sealed class FrameRuntime
    {
        internal const int DeltaMs = 0x1A00, TickCount = 0x1A04, Step30 = 0x1A08;
        internal const int ArtFrame = 0x1A0C, ArtCeil = 0x1A10, ArtChanged = 0x1A14, MeasuredRate = 0x1A18;
        readonly DrawRate drawRate;
        readonly ArtClock art = new ArtClock();
        readonly FrameSchedule schedule;
        readonly VisualClock clock = new VisualClock(Stopwatch.Frequency);
        readonly FrameFn callback;
        readonly long start = Stopwatch.GetTimestamp();
        readonly double[] zoomM = new double[2], zoomC = new double[2];
        readonly int cap;
        IntPtr data, gameClock;
        long sample;
        int frames, lastTick, lastMs;
        long visualMs;
        string metrics;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate uint FrameFn();

        [StructLayout(LayoutKind.Explicit)]
        struct SingleBits
        {
            [FieldOffset(0)] public float Float;
            [FieldOffset(0)] public int Bits;
        }

        public int WindowRate { get { return cap == 0 ? 2000 : cap; } }
        public int Units { get { return cap == 0 ? 240 : cap; } }
        public double Rotation = 1.0;
        public uint FrameCallback { get { return unchecked((uint)Marshal.GetFunctionPointerForDelegate(callback).ToInt32()); } }

        public FrameRuntime(int fps, string dir, bool stats)
        {
            cap = fps;
            drawRate = new DrawRate(fps, Stopwatch.Frequency);
            schedule = new FrameSchedule(cap, Stopwatch.Frequency);
            callback = BeginFrame;
            if (stats)
            {
                metrics = Path.Combine(dir, Game.Metrics);
                try { File.WriteAllText(metrics, "elapsed_ms,interval_ms,cap,frames,fps,ticks,client_ms\r\n"); }
                catch (IOException) { metrics = null; }
                catch (UnauthorizedAccessException) { metrics = null; }
            }
        }

        public void Attach(IntPtr memory, IntPtr clientClock)
        {
            data = memory;
            gameClock = clientClock;
            Marshal.WriteInt32(data, MeasuredRate, drawRate.Rate);
        }

        public void SetZoom(int index, double m, double c)
        {
            zoomM[index] = m;
            zoomC[index] = c;
        }

        void SetFloat(int offset, double value)
        {
            Marshal.WriteInt32(data, offset, new SingleBits { Float = (float)value }.Bits);
        }

        uint BeginFrame()
        {
            long now = schedule.Wait();
            clock.Advance(now);
            drawRate.Observe(now);
            Marshal.WriteInt32(data, MeasuredRate, drawRate.Rate);
            SetFloat(0xD40, drawRate.Rate / 1000.0);
            art.Update(unchecked((uint)Marshal.ReadInt32(gameClock)));
            Marshal.WriteInt32(data, ArtFrame, art.Frame);
            Marshal.WriteInt32(data, ArtCeil, art.Ceiling);
            Marshal.WriteInt32(data, ArtChanged, art.Changed ? 1 : 0);
            double seconds = clock.Seconds;
            double scale = 30 * seconds;
            visualMs += clock.Milliseconds;
            Marshal.WriteInt32(data, DeltaMs, clock.Milliseconds);
            Marshal.WriteInt32(data, Step30, 1 + (int)((long)visualMs * 30 / 1000));
            SetFloat(0x10, seconds);
            SetFloat(0x4F0, scale);
            SetFloat(0xC10, scale * Rotation);
            SetFloat(0xD44, Math.Pow(0.75, scale));
            SetFloat(0x1680, scale);
            for (int i = 0; i < 2; i++)
            {
                double m = zoomM[i];
                if (m == 0) continue;
                double factor = Math.Pow(m, scale);
                SetFloat(0xC00 + 8 * i, factor);
                SetFloat(0xC04 + 8 * i, zoomC[i] * (1 - factor) / (1 - m));
            }
            if (metrics != null) Sample(now);
            return unchecked((uint)((now - start) * 3000 / Stopwatch.Frequency + 1));
        }

        void Sample(long now)
        {
            if (sample == 0) sample = now;
            ++frames;
            if (now - sample < Stopwatch.Frequency) return;
            int ticks = Marshal.ReadInt32(data, TickCount);
            int ms = Marshal.ReadInt32(gameClock);
            double elapsed = (double)(now - sample) / Stopwatch.Frequency;
            try
            {
                File.AppendAllText(metrics, string.Format(CultureInfo.InvariantCulture,
                    "{0},{1:0.000},{2},{3},{4:0.00},{5},{6}\r\n",
                    (now - start) * 1000 / Stopwatch.Frequency, elapsed * 1000, FrameRate.Format(cap),
                    frames, frames / elapsed, ticks - lastTick, ms - lastMs));
            }
            catch (Exception) { metrics = null; }
            lastTick = ticks; lastMs = ms; frames = 0; sample = now;
        }
    }
}
