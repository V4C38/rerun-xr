"""Exercise the actual Editor fixture writer through production canonical resource parsing without Unity."""
from pathlib import Path
import unittest
from csharp_harness import execute

ROOT = Path(__file__).resolve().parents[1]


class Go2MeshFixtureTests(unittest.TestCase):
    def test_actual_fixture_writer_is_a_canonical_textured_mesh(self):
        runtime = ROOT / 'clients/unity/Packages/com.rerunxr.client/Runtime'
        protocol = (runtime / 'BinaryProtocol.cs').read_text()
        header = protocol[protocol.index('public sealed class BinaryHeader'):protocol.index('    public sealed class PointTile')]
        mesh_source = (runtime / 'MeshTile.cs').read_text()
        mesh = mesh_source[mesh_source.index('public sealed class MeshTile'):mesh_source.rfind('\n}')]
        editor = (ROOT / 'clients/unity/Assets/RerunXRUnityClient/Editor/Go2DemoVerification.cs').read_text()
        writer = editor[editor.index('static byte[] MeshFrame'):editor.index('\n    }\n}\n#endif', editor.index('static byte[] MeshFrame'))]
        execute('''using System;using System.IO;using System.Text;using System.Runtime.CompilerServices;
namespace RerunXR.Client {
static class VolumeTile { public const long MaximumF16Voxels=1; } // Unused VOLM branch dependency.
''' + header + mesh + '''
}
struct Vector3 {public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}}
class Program {
''' + writer + '''
static void Main(){
var corners=new[]{new Vector3(0,0,0),new Vector3(1,0,0),new Vector3(1,1,0),new Vector3(0,1,0)};
var bytes=MeshFrame(corners);var mesh=new RerunXR.Client.MeshTile(bytes);
if(mesh.Header.Flags!=0||mesh.Header.Minor!=1||mesh.Header.FourCC!="MESH"||mesh.Vertices!=4||mesh.Indices!=6||mesh.TextureBlobId!=2||mesh.OptionalFlags!=5||mesh.Min[0]!=0||mesh.Max[1]!=1)
throw new Exception("Actual Go2 Editor fixture is not the expected canonical textured quad");
Console.WriteLine("PASS actual Go2 Editor fixture writer and production BinaryHeader/MeshTile validation");
}
}
''')
