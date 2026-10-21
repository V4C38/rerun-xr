using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class LineRadiusSceneChecks
{
    public static void Run()
    {
        var scene = new SceneState();
        SceneSnapshot Snapshot(string kind, JToken scale, JToken? arrow = null)
        {
            var parameters = new JObject { ["radius_scale"] = scale };
            if (arrow != null) parameters["arrow_radii"] = arrow;
            return new SceneSnapshot { entities = new[] { new SceneEntity {
                entity_idx = 7, kind = kind, Parameters = parameters
            } } };
        }
        foreach (var kind in new[] { "lines", "skeleton", "instances" })
            foreach (var scale in new[] { 0.0, 1.0, 2.125 })
                scene.Apply(Snapshot(kind, scale, true));
        var before = scene.Representations;
        void Reject(SceneSnapshot snapshot)
        {
            try { scene.Apply(snapshot); }
            catch (InvalidDataException)
            {
                if (!ReferenceEquals(before, scene.Representations))
                    throw new Exception("Radius rejection changed the admitted scene");
                return;
            }
            throw new Exception("Invalid radius placement metadata accepted");
        }
        foreach (var invalid in new JToken[] { -1.0, double.NaN, double.PositiveInfinity, "1", true, JValue.CreateNull() })
            Reject(Snapshot("instances", invalid, true));
        foreach (var marker in new JToken?[] { null, false, "true", 1 })
            Reject(Snapshot("instances", 1.0, marker));
        Reject(Snapshot("points", 1.0, true));
        Console.WriteLine("PASS arrow-instance radius placement; strict typed markers, finite scale and atomic rejection");
    }
}
