#!/usr/bin/env python3
"""Inspect actual APK speech contents without installing or launching Android software."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import zipfile

EXPECTED_MANIFEST_SHA256 = 'fe7f6edc648996b49d1b9bdca40bbce1e7e22a84c24e4f6e30548fe8ec1e7619'
SERVICE = 'io.rerun.xr.assistant.LocalSpeechService'
JNI_PATH = 'lib/arm64-v8a/libsherpa-onnx-jni.so'
REQUIRED_CLASSES = {
    'io.rerun.xr.assistant.SpeechBridge',
    SERVICE,
    'com.k2fsa.sherpa.onnx.OnlineRecognizer',
    'com.k2fsa.sherpa.onnx.OfflineTts',
    'io.rerun.xr.assistant.ChatterboxEngine',
    'io.rerun.xr.assistant.ChatterboxTokenizer',
    'ai.onnxruntime.OrtEnvironment',
    'ai.onnxruntime.OrtSession',
    'ai.onnxruntime.OnnxTensor',
    'kotlin.jvm.functions.Function1',
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def elf_arm64(data):
    require(len(data) >= 64 and data[:4] == b'\x7fELF', 'Speech JNI is not an ELF library')
    require(data[4:6] == b'\x02\x01', 'Speech JNI must be little-endian ELF64')
    kind, machine = struct.unpack_from('<HH', data, 16)
    require(kind == 3 and machine == 183, 'Speech JNI must be an AArch64 shared library')
    return {'abi': 'arm64-v8a', 'elf_class': 64, 'elf_machine': 'AArch64',
            'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest()}


def dex_definitions(data, required):
    """Read class_defs/type_ids/string_ids; a string reference alone does not prove retention."""
    require(len(data) >= 112 and re.fullmatch(rb'dex\n0[3-4][0-9]\x00', data[:8]), 'Unsupported or truncated DEX')
    file_size, header_size, endian = struct.unpack_from('<III', data, 32)
    require(file_size == len(data) and header_size >= 112 and endian == 0x12345678, 'Invalid DEX header')
    strings, string_off, types, type_off = struct.unpack_from('<IIII', data, 56)
    classes, class_off = struct.unpack_from('<II', data, 96)
    for count, offset, stride in [(strings,string_off,4),(types,type_off,4),(classes,class_off,32)]:
        require(count <= 2000000 and offset <= len(data) and offset + count*stride <= len(data), 'DEX table exceeds file')
    wanted = {('L'+name.replace('.','/')+';').encode():name for name in required}
    found = set()
    for index in range(classes):
        type_index = struct.unpack_from('<I', data, class_off+index*32)[0]
        require(type_index < types, 'Invalid DEX class type index')
        string_index = struct.unpack_from('<I', data, type_off+type_index*4)[0]
        require(string_index < strings, 'Invalid DEX descriptor string index')
        offset = struct.unpack_from('<I', data, string_off+string_index*4)[0]
        # Skip the bounded ULEB128 UTF-16 length preceding modified UTF-8.
        for _ in range(5):
            require(offset < len(data), 'Truncated DEX string length')
            value = data[offset];offset += 1
            if value < 128:
                break
        else:
            raise ValueError('Invalid DEX string length')
        end = data.find(b'\0',offset,min(offset+65536,len(data)))
        require(end >= 0, 'Unterminated DEX class descriptor')
        descriptor = data[offset:end]
        if descriptor in wanted:
            found.add(wanted[descriptor])
    return found, classes


def manifest_nodes(dump):
    roots=[];stack=[]
    for line in dump.splitlines():
        stripped=line.lstrip();indent=len(line)-len(stripped)
        if stripped.startswith('E: '):
            node={'tag':stripped[3:].split()[0], 'attributes':{}, 'children':[]}
            while stack and stack[-1][0] >= indent:stack.pop()
            (stack[-1][1]['children'] if stack else roots).append(node)
            stack.append((indent,node))
        elif stripped.startswith('A: ') and stack:
            key,separator,value=stripped[3:].partition('=')
            if not separator:continue
            key=key.split('(',1)[0].rsplit(':',1)[-1]
            if value.startswith('"'):
                value=json.JSONDecoder().raw_decode(value)[0]
            else:
                value=value.strip().split(' (Raw:',1)[0]
            stack[-1][1]['attributes'][key]=value
    return roots


def walk(nodes):
    for node in nodes:
        yield node
        yield from walk(node['children'])


def false_value(value):
    return value in ('false','0','0x0','(type 0x12)0x0')


def inspect_manifest(dump):
    nodes=list(walk(manifest_nodes(dump)))
    app=next((n for n in nodes if n['tag']=='manifest'),None)
    require(app is not None,'Merged manifest root is missing')
    package=app['attributes'].get('package','')
    permission=[n for n in nodes if n['tag']=='uses-permission' and n['attributes'].get('name')=='android.permission.RECORD_AUDIO']
    require(permission,'Merged RECORD_AUDIO permission is missing')
    require(any('maxSdkVersion' not in n['attributes'] for n in permission),'RECORD_AUDIO must not be limited to an older Android SDK')
    services=[n for n in nodes if n['tag']=='service' and n['attributes'].get('name')==SERVICE]
    require(len(services)==1,'Merged speech service must occur exactly once')
    attributes=services[0]['attributes']
    require(false_value(attributes.get('exported')),'Speech service must explicitly be nonexported')
    require(attributes.get('process')==':assistant','Speech service must use the private :assistant process')
    require(not false_value(attributes.get('enabled','true')),'Speech service is disabled')
    require(false_value(attributes.get('isolatedProcess','false')),'Speech service must share app-private model permissions')
    return {'package':package,'record_audio_permission':True,'service':SERVICE,
            'exported':False,'process':':assistant','enabled':True}


def serialized_unity_file(header, size):
    if len(header)<48:return False
    version=int.from_bytes(header[8:12],'big')
    if version>=22 and version<40:
        metadata=int.from_bytes(header[20:24],'big');file_size=int.from_bytes(header[24:32],'big');data_off=int.from_bytes(header[32:40],'big')
    elif version>=9 and version<22:
        metadata=int.from_bytes(header[:4],'big');file_size=int.from_bytes(header[4:8],'big');data_off=int.from_bytes(header[12:16],'big')
    else:return False
    return file_size==size and 0<metadata<size and 20<=data_off<size


def compiled_resource_pins(archive):
    pattern=re.compile(rb'"manifest_sha256"\s*:\s*"'+EXPECTED_MANIFEST_SHA256.encode()+rb'"')
    found=[]
    for entry in archive.infolist():
        if not entry.filename.startswith('assets/bin/Data/') or '/Managed/' in entry.filename or entry.is_dir():continue
        with archive.open(entry) as stream:
            header=stream.read(48)
            if not serialized_unity_file(header,entry.file_size):continue
            tail=header;matched=False;named=False
            while True:
                block=stream.read(1024*1024)
                sample=tail+block
                matched=matched or pattern.search(sample) is not None
                named=named or b'SpeechPack' in sample
                if not block:break
                tail=sample[-512:]
            if matched and named:found.append(entry.filename)
    require(found,'Pinned SpeechPack JSON is missing from compiled Unity serialized resources')
    return found


def compiled_runtime_notices(archive):
    markers = [b'SpeechRuntimeNotice', b'GNU GENERAL PUBLIC LICENSE', b'MIT License',
               b'Alba MacKenna', b'CC-BY4.0', b'ChatterboxTurbo350M', b'ONNXRuntimeAndroid1.24.3',
               b'a1805f0e3610f0d5985f4abb51979620a012899e810019960310944bbcba509d',
               b'ed530aa113046142eb5115cf2fc9157854d0ffe1', b'f3ff95afc03640bc1399e113e83361192a2fafb4']
    found=[]
    for entry in archive.infolist():
        if not entry.filename.startswith('assets/bin/Data/') or '/Managed/' in entry.filename or entry.is_dir():continue
        with archive.open(entry) as stream:
            header=stream.read(48)
            if not serialized_unity_file(header,entry.file_size):continue
            present=set();tail=header
            while True:
                block=stream.read(1024*1024);sample=tail+block
                present.update(marker for marker in markers if marker in sample)
                if not block:break
                tail=sample[-512:]
            if len(present)==len(markers):found.append(entry.filename)
    require(found,'Compiled speech runtime/model/reference notices and corresponding-source references are missing')
    return {'compiled_unity_entries':found,'espeak_license':'GPLv3-or-later','piper_license':'MIT',
            'chatterbox_license':'MIT','onnxruntime_license':'MIT','alba_reference_license':'CC-BY-4.0'}


def aapt2_path(explicit):
    if explicit:return explicit
    sdk=os.environ.get('ANDROID_HOME') or os.environ.get('ANDROID_SDK_ROOT')
    candidates=list((Path(sdk)/'build-tools').glob('*/aapt2')) if sdk else []
    require(candidates,'Set ANDROID_HOME or pass --aapt2 for merged manifest inspection')
    return max(candidates,key=lambda p:tuple(map(int,re.findall(r'\d+',p.parent.name))))


def inspect(apk,aapt2):
    result={'result':'failed','scope':'static actual-APK contents; no Android app launch or native inference',
            'apk':str(apk.resolve()),'apk_sha256':hashlib.file_digest(apk.open('rb'),'sha256').hexdigest(),
            'hardware_verified':False,'native_execution_verified':False,'checks':{},'errors':[]}
    def check(name,operation):
        try:result['checks'][name]={'result':'passed','evidence':operation()}
        except (ValueError,KeyError,zipfile.BadZipFile,subprocess.SubprocessError,OSError) as error:
            result['checks'][name]={'result':'failed','error':str(error)};result['errors'].append(name+': '+str(error))
    with zipfile.ZipFile(apk) as archive:
        names=archive.namelist()
        check('arm64_sherpa_jni',lambda:elf_arm64(archive.read(JNI_PATH)))
        check('arm64_onnxruntime',lambda:elf_arm64(archive.read('lib/arm64-v8a/libonnxruntime.so')))
        check('arm64_onnxruntime_java_jni',lambda:elf_arm64(archive.read('lib/arm64-v8a/libonnxruntime4j_jni.so')))
        def classes():
            found=set();defined=0;dex_files=[]
            for entry in archive.infolist():
                if not re.fullmatch(r'classes(?:[2-9]|[1-9][0-9]+)?\.dex',entry.filename):continue
                require(entry.file_size<=128*1024*1024,'DEX exceeds inspection bound')
                present,count=dex_definitions(archive.read(entry),REQUIRED_CLASSES);found.update(present);defined+=count;dex_files.append(entry.filename)
            require(REQUIRED_CLASSES<=found,'Actual DEX class definitions missing: '+', '.join(sorted(REQUIRED_CLASSES-found)))
            return {'dex_files':dex_files,'total_class_definitions':defined,'required_class_definitions':sorted(found)}
        check('reflection_classes_retained',classes)
        def no_weights():
            forbidden=[name for name in names if name.lower().endswith(('.onnx','.ort','.safetensors','.gguf')) or '/speech/' in name.lower() or Path(name).name=='voices.bin']
            require(not forbidden,'Model weights must be provisioned separately: '+', '.join(forbidden[:12]))
            return {'onnx_or_model_weight_entries':0,'separate_paired_host_provisioning':True}
        check('model_weights_excluded',no_weights)
        check('compiled_speech_pack_pin',lambda:{'manifest_sha256':EXPECTED_MANIFEST_SHA256,'compiled_unity_entries':compiled_resource_pins(archive)})
        check('compiled_runtime_licenses',lambda:compiled_runtime_notices(archive))
    def merged():
        dump=subprocess.check_output([str(aapt2),'dump','xmltree','--file','AndroidManifest.xml',str(apk)],text=True,stderr=subprocess.PIPE,timeout=30)
        return inspect_manifest(dump)
    check('merged_manifest',merged)
    if not result['errors']:result['result']='passed'
    return result


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--apk',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--aapt2',type=Path)
    args=parser.parse_args()
    try:result=inspect(args.apk,aapt2_path(args.aapt2))
    except (ValueError,OSError,zipfile.BadZipFile) as error:result={'result':'failed','apk':str(args.apk),'errors':[str(error)],'hardware_verified':False,'native_execution_verified':False}
    args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2))
    return 0 if result['result']=='passed' else 1


if __name__=='__main__':raise SystemExit(main())
