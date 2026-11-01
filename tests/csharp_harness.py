"""Run isolated production C# method harnesses using the standard .NET SDK."""
from pathlib import Path
import subprocess
import tempfile

def execute(source):
    with tempfile.TemporaryDirectory(prefix="rerun-xr-csharp-") as directory:
        root=Path(directory)
        (root/'Program.cs').write_text(source)
        (root/'Harness.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>')
        result=subprocess.run(['dotnet','run','--project',str(root/'Harness.csproj'),'--artifacts-path',str(root/'artifacts')],capture_output=True,text=True,timeout=120)
        if result.returncode:raise AssertionError(result.stdout+result.stderr)
        print(result.stdout,end='')
