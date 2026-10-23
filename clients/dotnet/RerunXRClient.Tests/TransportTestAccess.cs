using System.Net.WebSockets;
using System.Reflection;
using RerunXR.Client;

// Fault injection stays in the owning host transport; production sessions expose no socket API.
static class TransportTestAccess
{
    static object Owner(RerunXRSession session) => typeof(RerunXRSession)
        .GetField("hostTransport", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
    public static WebSocket Get(RerunXRSession session)
    {
        var owner = Owner(session);
        return (WebSocket)owner.GetType().GetField("socket", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    }
    public static void Set(RerunXRSession session, WebSocket socket)
    {
        var owner = Owner(session);
        owner.GetType().GetField("socket", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, socket);
    }
}
