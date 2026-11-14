"""Atomic copy-on-write staging for immutable recording artifacts."""
from __future__ import annotations

import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile


def reserve_bytes():
    # Preserve the base 30 GiB plus the concurrent main APK's 3 GiB slot.
    value=int(os.environ.get('RERUN_XR_COPY_RESERVE_BYTES',33*1024**3))
    if value<30*1024**3:
        raise ValueError('Immutable artifact copies must preserve the 30 GiB reserve')
    return value


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()


def require_unused_target(path):
    if not path.exists():
        return
    executable=shutil.which('lsof')
    if executable is None:
        raise RuntimeError('Cannot replace an existing artifact without checking its open files')
    result=subprocess.run([executable,'-t',str(path)],capture_output=True,text=True)
    if result.returncode==0 or result.stdout.strip():
        raise RuntimeError('Preserve the artifact while another process uses it: '+str(path))
    if result.returncode!=1:
        raise RuntimeError('Could not determine whether the existing artifact is in use: '+str(path))


def atomic_cow_copy(source,target,*,expected_sha256=None,minimum_free_bytes=None):
    """Clone on APFS; admit a normal copy only with its full byte budget free.

    The source and existing target remain unchanged until a completed temporary
    copy has its exact content hash. No hard links or compiler-cache copies.
    """
    source,target=Path(source),Path(target)
    if not source.is_file() or source.is_symlink() or target.is_symlink():
        raise ValueError('Immutable artifact staging requires regular source/target files')
    expected_sha256=expected_sha256 or digest(source)
    if source.resolve()==target.resolve():
        if digest(source)!=expected_sha256:
            raise ValueError('Existing immutable artifact content differs')
        return dict(method='already_in_place',bytes=source.stat().st_size,sha256=expected_sha256)
    target.parent.mkdir(parents=True,exist_ok=True)
    minimum_free_bytes=reserve_bytes() if minimum_free_bytes is None else minimum_free_bytes
    if minimum_free_bytes<30*1024**3:
        raise ValueError('Artifact staging reserve is below 30 GiB')
    if shutil.disk_usage(target.parent).free<minimum_free_bytes:
        raise RuntimeError('Restore the required free-space reserve before artifact staging')
    require_unused_target(target)
    source_before=source.stat()
    descriptor,name=tempfile.mkstemp(prefix='.'+target.name+'.cow-',dir=target.parent)
    os.close(descriptor);temporary=Path(name);temporary.unlink()
    try:
        same_filesystem=source_before.st_dev==target.parent.stat().st_dev
        result=subprocess.run(['/bin/cp','-c',str(source),str(temporary)],capture_output=True,text=True) if same_filesystem else None
        method='apfs_cow_clone'
        if result is None or result.returncode:
            temporary.unlink(missing_ok=True)
            if shutil.disk_usage(target.parent).free<minimum_free_bytes+source_before.st_size:
                raise RuntimeError('APFS clone unavailable and a full artifact copy would consume the storage reserve')
            shutil.copyfile(source,temporary)
            method='budgeted_full_copy'
        if temporary.stat().st_size!=source_before.st_size or digest(temporary)!=expected_sha256:
            raise ValueError('Staged immutable artifact differs from its pinned content')
        source_after=source.stat()
        if (source_after.st_size,source_after.st_mtime_ns)!=(source_before.st_size,source_before.st_mtime_ns):
            raise ValueError('Immutable artifact changed during staging')
        require_unused_target(target)
        temporary.replace(target)
        return dict(method=method,bytes=source_before.st_size,sha256=expected_sha256)
    finally:
        temporary.unlink(missing_ok=True)
