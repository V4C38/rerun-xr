using System.Buffers.Binary;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class ResourceContentIdChecks
{
    public static void Run()
    {
        var golden = JObject.Parse(File.ReadAllText("tests/fixtures/resource-cache/content-id-goldens.json"));
        int count = 0;
        foreach (var item in (JArray)golden["cases"]!)
        {
            int length = (int)item["payload_length"]!;
            var frame = new byte[BinaryHeader.Size + length];
            Encoding.ASCII.GetBytes((string)item["fourcc"]!).CopyTo(frame, 0);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(20), length);
            for (int i = 0; i < length; i++) frame[BinaryHeader.Size + i] = (byte)(i % 251);
            ulong expected = ulong.Parse((string)item["blob_id"]!);
            if (ResourceContentId.Compute(frame) != expected) throw new Exception("Independent content-ID boundary mismatch: " + item);
            // Ownership, delivery minor and stored identity do not belong to the
            // canonical FourCC||payload stream.
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), 1);
            frame[8] = 123; frame[16] = 45;
            if (ResourceContentId.Compute(frame) != expected) throw new Exception("Content ID included mutable header ownership");
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            try { ResourceContentId.Compute(frame, cancellation.Token); throw new Exception("Cancelled identity accepted"); }
            catch (OperationCanceledException) { }
            count++;
        }
        Console.WriteLine("PASS: canonical content-ID word/tail/block/chunk boundaries, ownership and cancellation (" + count + " independent Rust vectors)");
    }
}
