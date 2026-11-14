#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Exercises the real pipe worker against a blocked sink and a failed sink.</summary>
    public static class ReviewFrameEncoderVerification
    {
        public static void Run()
        {
            Verify();
            UnityEngine.Debug.Log("RERUN_XR_REVIEW_ENCODER_VERIFICATION passed");
            EditorApplication.Exit(0);
        }

        internal static void Verify()
        {
            var sink = new ControlledSink();
            var writer = new ReviewFrameEncoder(sink, 3);
            try
            {
                Require(writer.TryEnqueue(0, new byte[] { 1, 2, 3 }), "First frame rejected");
                Require(sink.Entered.Wait(5000), "Encoder consumer did not reach the blocked pipe");
                Require(writer.TryEnqueue(1, new byte[] { 4, 5, 6 }), "Second frame rejected");
                Require(writer.TryEnqueue(2, new byte[] { 7, 8, 9 }), "Third frame rejected");
                Require(writer.TryEnqueue(3, new byte[] { 10, 11, 12 }), "Fourth frame rejected");
                var clock = Stopwatch.StartNew();
                Require(!writer.CanAcceptFrame && !writer.TryEnqueue(4, new byte[] { 13, 14, 15 }), "Full queue admitted a frame");
                writer.Complete();
                Require(clock.Elapsed.TotalMilliseconds < 500, "Queue admission/completion waited on the encoder pipe");
                var pending = writer.Inspect();
                Require(pending.accepted_frames == 4 && pending.pending_frames == 4 && pending.written_frames == 0 && !pending.completed,
                    "Bound must include the frame blocked in the pipe");
                Require(!sink.Closed, "Encoder EOF was sent before queued frames drained");
            }
            finally { sink.Release.Set(); writer.Complete(); }
            Require(SpinWait.SpinUntil(() => writer.Inspect().completed, 5000), "Encoder did not drain after the pipe resumed");
            writer.ThrowIfFailed();
            var done = writer.Inspect();
            Require(done.accepted_frames == 4 && done.written_frames == 4 && done.peak_pending_frames == 4 && sink.Closed,
                "Encoder completion dropped frames or omitted EOF");
            Require(sink.Bytes.SequenceEqual(Enumerable.Range(1, 12).Select(value => (byte)value)), "Encoder duplicated/reordered frame bytes");

            var failedSink = new ControlledSink { FailWrites = true };
            failedSink.Release.Set();
            var failed = new ReviewFrameEncoder(failedSink, 3);
            Require(failed.TryEnqueue(0, new byte[] { 1, 2, 3 }), "Failure fixture frame rejected");
            failed.Complete();
            Require(SpinWait.SpinUntil(() => failed.Inspect().completed, 5000), "Failed pipe did not terminate");
            bool observed = false;
            try { failed.ThrowIfFailed(); } catch (IOException) { observed = true; }
            Require(observed && failed.Inspect().written_frames == 0 && failed.Inspect().failure != null && failedSink.Closed,
                "Encoder failure could be mistaken for successful/truncated output");
        }

        static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }

        sealed class ControlledSink : Stream
        {
            internal readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false), Release = new ManualResetEventSlim(false);
            readonly MemoryStream output = new MemoryStream();
            internal bool FailWrites;
            internal volatile bool Closed;
            internal byte[] Bytes => output.ToArray();
            public override void Write(byte[] buffer, int offset, int count)
            {
                Entered.Set();
                if (!Release.Wait(10000)) throw new TimeoutException("Blocked pipe fixture was not released");
                if (FailWrites) throw new IOException("Expected broken encoder pipe");
                output.Write(buffer, offset, count);
            }
            protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
#endif
