#!/usr/bin/env python3
"""Compile current worktree sources against the qualified project's real Unity API references.

Reuses response files and reference assemblies read-only; outputs are small external
qualification artifacts, never a copied or cold Unity Library. This is API compilation,
not a Unity import, shader render, Android package, or physical-device claim.
"""
import argparse
import hashlib
import json
import subprocess
from pathlib import Path


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--reference-project', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Repositories/pico-rerun-integration/clients/unity'))
    p.add_argument('--output', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/ai-assistant/unity-api'))
    p.add_argument('--editor-root', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Applications/Unity/6000.3.26f1/Unity.app/Contents'))
    args = p.parse_args()
    repository = Path(__file__).resolve().parents[1]
    current = repository / 'clients/unity'
    args.output.mkdir(parents=True, exist_ok=True)
    compiler = args.editor_root / 'Resources/Scripting/DotNetSdkRoslyn/csc.dll'
    dotnet = args.editor_root / 'Resources/Scripting/NetCoreRuntime/dotnet'
    report = {'scope': 'actual-unity-api-compilation-only', 'checks': [], 'files': {}}
    for name, source_root,template_name in [('RerunXRClient', current / 'Packages/com.rerunxr.client/Runtime','RerunXRClient'), ('RerunXRClient-AndroidAPI',current/'Packages/com.rerunxr.client/Runtime','RerunXRClient'), ('Assembly-CSharp', current / 'Assets/RerunXRUnityClient/Runtime','Assembly-CSharp'), ('Assembly-CSharp-AndroidAPI',current/'Assets/RerunXRUnityClient/Runtime','Assembly-CSharp'),('Assembly-CSharp-Editor',current/'Assets/RerunXRUnityClient/Editor','Assembly-CSharp-Editor')]:
        templates = sorted((args.reference_project / 'Library/Bee/artifacts').glob('*/' + template_name + '.rsp'), key=lambda f: f.stat().st_mtime, reverse=True)
        if name=='Assembly-CSharp':templates=[f for f in templates if '-define:UNITY_EDITOR\n' in f.read_text()]
        if not templates:
            raise RuntimeError('A warm qualified Unity response file is required for ' + name)
        template = templates[0]
        lines = []
        for line in template.read_text().splitlines():
            if line.startswith(('-out:', '-refout:')) or line.strip('"').endswith('.cs'):
                continue
            if line.startswith('-r:') and 'RerunXRClient.ref.dll' in line:
                client='RerunXRClient-AndroidAPI.ref.dll' if name=='Assembly-CSharp-AndroidAPI' else 'RerunXRClient.ref.dll'
                line = '-r:"' + str(args.output / client) + '"'
            if line.startswith('-r:') and '/Assembly-CSharp.ref.dll' in line:
                line = '-r:"' + str(args.output / 'Assembly-CSharp.ref.dll') + '"'
            if name.endswith('-AndroidAPI') and line.startswith('-define:'):
                defines=[d for d in line[len('-define:'):].split(';') if d and not d.startswith(('UNITY_EDITOR','UNITY_STANDALONE','UNITY_IOS'))]
                for required in ('UNITY_ANDROID','DEVELOPMENT_BUILD'):
                    if required not in defines:defines.append(required)
                line='-define:'+';'.join(defines)
            lines.append(line)
        lines += ['-out:"' + str(args.output / (name + '.dll')) + '"', '-refout:"' + str(args.output / (name + '.ref.dll')) + '"']
        sources = sorted(source_root.rglob('*.cs'))
        if name in ('Assembly-CSharp','Assembly-CSharp-AndroidAPI'):sources+=sorted((current/'Assets/RerunXRUnityClient/Spikes').rglob('*.cs'))
        for source in sources:
            lines.append('"' + str(source) + '"')
            report['files'][str(source.relative_to(repository))] = hashlib.sha256(source.read_bytes()).hexdigest()
        response = args.output / (name + '.rsp')
        response.write_text('\n'.join(lines) + '\n')
        command = [str(dotnet), str(compiler), '@' + str(response)]
        result = subprocess.run(command, cwd=args.reference_project, capture_output=True, text=True)
        (args.output / (name + '.log')).write_text(result.stdout + result.stderr)
        report['checks'].append({'assembly': name, 'source_count': len(sources), 'exit_code': result.returncode, 'reference_template': str(template)})
        (args.output / 'verification.json').write_text(json.dumps(report, indent=2) + '\n')
        print(name, result.returncode)
        if result.returncode:
            print((result.stdout + result.stderr)[-12000:])
            return result.returncode
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
