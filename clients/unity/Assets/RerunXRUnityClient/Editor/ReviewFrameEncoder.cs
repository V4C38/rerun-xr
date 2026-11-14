#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace RerunXR.Spikes.Editor
{
    /// <summary>A single consumer owns the encoder pipe. No pipe operation runs on Unity's thread.</summary>
    internal sealed class ReviewFrameEncoder
    {
        internal sealed class Statistics
        {
            public int capacity, pending_frames, peak_pending_frames;
            public long accepted_frames, written_frames;
            public double maximum_pipe_write_ms, total_pipe_write_ms, pending_without_progress_ms;
            public bool completed;
            public string failure;
        }

        readonly object gate = new object();
        readonly Queue<byte[]> queue = new Queue<byte[]>();
        readonly Stream pipe;
        readonly Action closeInput;
        readonly Thread worker;
        readonly int capacity, frameBytes;
        int pending, peakPending;
        long accepted, written, progressAt;
        double maximumWriteMs, totalWriteMs;
        bool completing, completed;
        Exception failure;

        internal ReviewFrameEncoder(Stream encoderInput, int frameBytes, int capacity = 4, Action closeInput = null)
        {
            pipe = encoderInput ?? throw new ArgumentNullException(nameof(encoderInput));
            if (frameBytes < 1) throw new ArgumentOutOfRangeException(nameof(frameBytes));
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            this.frameBytes = frameBytes;
            this.capacity = capacity;
            this.closeInput = closeInput ?? new Action(pipe.Dispose);
            worker = new Thread(WriteFrames) { IsBackground = true, Name = "Review video encoder pipe" };
            worker.Start();
        }

        // There is exactly one producer. The consumer can only free capacity between this
        // check and TryEnqueue; checking first avoids rendering/allocating a rejected frame.
        internal bool CanAcceptFrame
        {
            get { lock (gate) { CheckFailure(); return !completing && pending < capacity; } }
        }

        internal bool TryEnqueue(long index, byte[] pixels)
        {
            if (pixels == null || pixels.Length != frameBytes)
                throw new ArgumentException("Encoder frame has the wrong byte count", nameof(pixels));
            lock (gate)
            {
                CheckFailure();
                if (completing) throw new InvalidOperationException("Review encoder input is complete");
                if (pending >= capacity) return false;
                if (index != accepted) throw new InvalidOperationException("Review encoder frames must be unique and ordered");
                // The newly allocated byte array is transferred to this worker and never reused.
                queue.Enqueue(pixels);
                if (pending++ == 0) progressAt = Stopwatch.GetTimestamp();
                peakPending = Math.Max(peakPending, pending);
                accepted++;
                Monitor.Pulse(gate);
                return true;
            }
        }

        internal void Complete()
        {
            lock (gate) { completing = true; Monitor.Pulse(gate); }
        }

        internal void ThrowIfFailed() { lock (gate) CheckFailure(); }

        internal Statistics Inspect()
        {
            lock (gate)
                return new Statistics
                {
                    capacity = capacity, pending_frames = pending, peak_pending_frames = peakPending,
                    accepted_frames = accepted, written_frames = written,
                    maximum_pipe_write_ms = maximumWriteMs, total_pipe_write_ms = totalWriteMs,
                    pending_without_progress_ms = pending == 0 ? 0 : ElapsedMs(progressAt),
                    completed = completed, failure = failure?.ToString()
                };
        }

        void CheckFailure()
        {
            if (failure != null) throw new IOException("Background review encoder failed", failure);
        }

        static double ElapsedMs(long since) => (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency;

        void WriteFrames()
        {
            try
            {
                while (true)
                {
                    byte[] pixels;
                    lock (gate)
                    {
                        while (queue.Count == 0 && !completing) Monitor.Wait(gate);
                        if (queue.Count == 0) break;
                        pixels = queue.Dequeue();
                    }
                    long began = Stopwatch.GetTimestamp();
                    try { pipe.Write(pixels, 0, pixels.Length); }
                    finally
                    {
                        double milliseconds = ElapsedMs(began);
                        lock (gate)
                        {
                            maximumWriteMs = Math.Max(maximumWriteMs, milliseconds);
                            totalWriteMs += milliseconds;
                        }
                    }
                    lock (gate)
                    {
                        written++;
                        pending--;
                        progressAt = Stopwatch.GetTimestamp();
                    }
                }
            }
            catch (Exception error) { lock (gate) failure = error; }
            finally
            {
                // EOF reaches ffmpeg only after the last admitted frame. Closing the pipe
                // can itself block/fail, so it also belongs exclusively to this worker.
                try { closeInput(); }
                catch (Exception error) { lock (gate) { if (failure == null) failure = error; } }
                lock (gate)
                {
                    queue.Clear();
                    pending = 0;
                    completing = completed = true;
                }
            }
        }
    }
}
#endif
