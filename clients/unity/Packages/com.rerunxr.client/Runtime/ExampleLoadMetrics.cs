#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>One source-opening transaction. Thread-safe diagnostics; never controls replay admission.</summary>
    public sealed class ExampleLoadMetrics
    {
        readonly object gate = new object();
        readonly long started = Stopwatch.GetTimestamp();
        readonly Dictionary<string, (long Ticks, long Calls)> phases = new Dictionary<string, (long, long)>();
        readonly Dictionary<string, long> bytes = new Dictionary<string, long>(), counts = new Dictionary<string, long>();
        readonly JObject metadata = new JObject();
        long ended;
        string result = "opening";
        sealed class FinishedMeasurement : IDisposable { public void Dispose() { } }
        static readonly IDisposable finishedMeasurement = new FinishedMeasurement();

        sealed class Measurement : IDisposable
        {
            ExampleLoadMetrics? owner;
            readonly string phase;
            readonly long started = Stopwatch.GetTimestamp();
            public Measurement(ExampleLoadMetrics owner, string phase) { this.owner = owner; this.phase = phase; }
            public void Dispose()
            {
                var current = System.Threading.Interlocked.Exchange(ref owner, null);
                if (current == null) return;
                lock (current.gate)
                {
                    if (current.ended != 0) return;
                    current.phases.TryGetValue(phase, out var prior);
                    current.phases[phase] = (prior.Ticks + Stopwatch.GetTimestamp() - started, prior.Calls + 1);
                }
            }
        }

        public IDisposable Measure(string phase)
        {
            lock (gate) return ended == 0 ? new Measurement(this, phase) : finishedMeasurement;
        }
        public void AddBytes(string kind, long value)
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            lock (gate) { if (ended == 0) { bytes.TryGetValue(kind, out long prior); bytes[kind] = checked(prior + value); } }
        }
        public void Count(string name, long value = 1)
        {
            lock (gate) { if (ended == 0) { counts.TryGetValue(name, out long prior); counts[name] = checked(prior + value); } }
        }
        public void Set(string name, JToken? value)
        {
            lock (gate) { if (ended == 0) metadata[name] = value?.DeepClone() ?? JValue.CreateNull(); }
        }
        public void Complete(string outcome)
        {
            lock (gate) { if (ended == 0) { result = outcome; ended = Stopwatch.GetTimestamp(); } }
        }
        public JObject Snapshot()
        {
            lock (gate)
            {
                var measured = new JObject();
                foreach (var pair in phases) measured[pair.Key] = new JObject {
                    ["milliseconds"] = Milliseconds(pair.Value.Ticks), ["calls"] = pair.Value.Calls };
                return new JObject {
                    ["schema"] = 1, ["result"] = result,
                    ["elapsed_milliseconds"] = Milliseconds((ended == 0 ? Stopwatch.GetTimestamp() : ended) - started),
                    ["metadata"] = metadata.DeepClone(), ["phases"] = measured,
                    ["bytes"] = JObject.FromObject(bytes), ["counts"] = JObject.FromObject(counts),
                    ["phase_times_can_overlap"] = true,
                    ["clock"] = "System.Diagnostics.Stopwatch", ["hardware_verified"] = false
                };
            }
        }
        static double Milliseconds(long ticks) => Math.Round(ticks * 1000d / Stopwatch.Frequency, 3);
    }
}
