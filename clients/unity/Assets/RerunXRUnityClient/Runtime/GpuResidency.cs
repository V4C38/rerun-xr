using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using Unity.Collections;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Fixed PNTS slots; copies wire payloads once, without decoding point records.</summary>
    public sealed class GpuResidency : IDisposable
    {
        public const int MaxPoints = 16384, SlotBytes = 48 + MaxPoints * 12;
        public readonly GraphicsBuffer Arena, Slots;
        readonly Dictionary<ulong, int> resident = new Dictionary<ulong, int>();
        readonly LinkedList<ulong> lru = new LinkedList<ulong>();
        readonly Stack<int> free = new Stack<int>();
        readonly int capacity;
        public int Count { get; private set; }
        public GpuResidency(int maxBytes)
        {
            capacity = maxBytes / SlotBytes;
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            Arena = new GraphicsBuffer(GraphicsBuffer.Target.Raw, GraphicsBuffer.UsageFlags.LockBufferForWrite, capacity * SlotBytes / 4, 4);
            Slots = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, 4);
            for (var i = capacity - 1; i >= 0; i--) free.Push(i);
        }
        public bool Apply(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)
        {
            var required = new HashSet<ulong>(references); var slots = new List<uint>();
            if (required.Count > capacity) throw new InvalidOperationException("Visible tiles exceed GPU budget; lower the server point budget");
            foreach (var id in required)
            {
                if (!resident.TryGetValue(id, out var slot))
                {
                    var bytes = cache.Get(id); if (bytes == null) continue;
                    var tile = new PointTile(bytes);
                    if (uploadBytes < tile.Header.PayloadLength) continue;
                    if (free.Count == 0)
                    {
                        var victim = lru.First;
                        while (victim != null && required.Contains(victim.Value)) victim = victim.Next;
                        if (victim == null) throw new InvalidOperationException("No evictable GPU slot");
                        free.Push(resident[victim.Value]); resident.Remove(victim.Value); lru.Remove(victim);
                    }
                    slot = free.Pop();
                    var mapped = Arena.LockBufferForWrite<uint>(slot * SlotBytes / 4, tile.Header.PayloadLength / 4);
                    NativeArray<byte>.Copy(bytes, BinaryHeader.Size, mapped.Reinterpret<byte>(4), 0, tile.Header.PayloadLength);
                    Arena.UnlockBufferAfterWrite<uint>(tile.Header.PayloadLength / 4);
                    resident.Add(id, slot); uploadBytes -= tile.Header.PayloadLength;
                }
                lru.Remove(id); lru.AddLast(id); slots.Add((uint)slot);
            }
            if (slots.Count != 0) Slots.SetData(slots.ToArray()); Count = slots.Count;
            return Count == required.Count;
        }
        public void Dispose() { Arena.Dispose(); Slots.Dispose(); }
    }
}
