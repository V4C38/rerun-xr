using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class RecordedEntityBrowserChecks
{
    static void Need(bool value, string reason) { if (!value) throw new Exception(reason); }
    public static void Run()
    {
        var catalog = new JObject { ["entities"] = new JArray(Enumerable.Range(1, 55).Select(i =>
            new JObject { ["entity_idx"] = i, ["path"] = "/world/" + i.ToString("D2") })) };
        var active = new[] { new RecordedEntityBrowserEntry(3, "/incorrect-alias", new PresentationKey(4, 3), image: true),
            new RecordedEntityBrowserEntry(99, "/world/99", new PresentationKey(4, 99), spatial: true) };
        var rows = RecordedEntityBrowserCatalog.Build(catalog, active);
        Need(rows.Length == 56 && rows.Select(row => row.Id).Distinct().Count() == 56, "Whole recording catalogue lost or duplicated source identities");
        Need(rows[2].Path == "/world/03" && rows[2].Image && rows[2].Key?.ViewId == 4, "Current presentation replaced the original catalogue path");
        Need(rows.Count(row => row.Key.HasValue) == 2 && rows.Any(row => row.Id == 20 && !row.Key.HasValue), "Inactive recorded sources were omitted or made actionable");
        var noCurrent = RecordedEntityBrowserCatalog.Build(catalog, Array.Empty<RecordedEntityBrowserEntry>());
        Need(noCurrent.Length == 55 && noCurrent.All(row => !row.Key.HasValue), "A cursor with no current representations lost the recording catalogue");
        var refreshed = RecordedEntityBrowserCatalog.Build(catalog, active.Reverse());
        Need(rows.Select(row => row.Id).SequenceEqual(refreshed.Select(row => row.Id)), "Catalogue order depends on representation order");
        var sameNames = RecordedEntityBrowserCatalog.Build(new JObject { ["entities"] = new JArray(
            new JObject { ["entity_idx"] = 2, ["path"] = "/two/rgb" },
            new JObject { ["entity_idx"] = 1, ["path"] = "/one/rgb" }) }, Array.Empty<RecordedEntityBrowserEntry>());
        Need(sameNames.Length == 2 && sameNames[0].Id == 1, "Equal friendly names collapsed distinct source paths");
        var large = new JObject { ["entities"] = new JArray(Enumerable.Range(0, 1024).Select(i =>
            new JObject { ["entity_idx"] = i, ["path"] = "/source/" + i.ToString("D4") })) };
        Need(RecordedEntityBrowserCatalog.Build(large, Array.Empty<RecordedEntityBrowserEntry>()).Length == 1024, "Catalogue truncated entries to the visible pool capacity");
        try {
            RecordedEntityBrowserCatalog.Build(new JObject { ["entities"] = new JArray(
                new JObject { ["entity_idx"] = 1, ["path"] = "/a" }, new JObject { ["entity_idx"] = 1, ["path"] = "/b" }) }, active);
            throw new Exception("Conflicting catalogue IDs were accepted");
        } catch (System.IO.InvalidDataException) { }
        Console.WriteLine("PASS recorded entity catalogue: complete union, stable identity, inactive rows and bounded admission");
    }
}
