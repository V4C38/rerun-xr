"""Only the byte-identical Android branch can reuse the qualified APK."""
import copy
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest import mock


class EditorCaptureEquivalenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec=importlib.util.spec_from_file_location('editor_capture_review',Path(__file__).resolve().parents[1]/'scripts/create-review.py')
        cls.review=importlib.util.module_from_spec(spec);spec.loader.exec_module(cls.review)

    def setUp(self):
        self.scratch=tempfile.TemporaryDirectory();self.addCleanup(self.scratch.cleanup)
        self.repo=Path(self.scratch.name).resolve();self.project=self.repo/'clients/unity'
        self.source=self.project/self.review.EDITOR_CAPTURE_PATH;self.source.parent.mkdir(parents=True)
        self.old=b'before\n  public static float DeltaTime=>Capturing?1f/30:Time.unscaledDeltaTime;\nafter\n'
        self.new=b'before\n#if UNITY_EDITOR\n  public static float DeltaTime=>CaptureFrameDeltaTime;\n#else\n  public static float DeltaTime=>Capturing?1f/30:Time.unscaledDeltaTime;\n#endif\nafter\n'
        self.source.write_bytes(self.new)
        self.qualified={str(self.source):self.sha(self.old)}
        self.map=self.repo/'source-identity.json';self.map.write_text(json.dumps({'files':self.qualified}))
        self.proof=dict(schema=1,path=self.review.EDITOR_CAPTURE_PATH,qualified_source_utf8=self.old.decode(),editor_source_utf8=self.new.decode(),qualified_raw_sha256=self.sha(self.old),editor_raw_sha256=self.sha(self.new),android_source_sha256=self.sha(self.old),android_byte_identical=True,qualified_source_identity=str(self.map),qualified_source_identity_sha256=self.sha(self.map.read_bytes()))

    @staticmethod
    def sha(raw):return hashlib.sha256(raw).hexdigest()

    def test_identical_android_bytes_admit_only_the_single_editor_hook(self):
        self.assertEqual(self.review.android_capture_source(self.new),self.old)
        accepted=self.review.assert_qualified_runtime(self.project,{self.review.EDITOR_CAPTURE_PATH:self.sha(self.new)},self.qualified,self.proof)
        self.assertEqual(accepted,self.proof)
        with self.assertRaisesRegex(AssertionError,'APK runtime differs'):
            self.review.assert_qualified_runtime(self.project,{self.review.EDITOR_CAPTURE_PATH:self.sha(self.new)},self.qualified)

    def test_changed_android_code_cannot_be_hidden_by_rehashing_current_source(self):
        altered=self.new.replace(b'Capturing?1f/30',b'Capturing?1f/60');self.source.write_bytes(altered)
        self.proof.update(editor_source_utf8=altered.decode(),editor_raw_sha256=self.sha(altered),android_source_sha256=self.sha(self.review.android_capture_source(altered)))
        with self.assertRaisesRegex(AssertionError,'Android capture source differs'):
            self.review.validate_editor_capture_equivalence(self.project,self.proof)

    def test_rejects_nested_extra_reordered_missing_or_nonliteral_directives(self):
        samples=[self.new.replace(b'#if UNITY_EDITOR\n',b'#if UNITY_EDITOR && DEBUG\n'),self.new.replace(b'#else\n',b'#else\r\n'),self.new.replace(b'#endif\n',b''),self.new+b'#if DEBUG\nx\n#endif\n',self.new.replace(b'#else\n',b'#if DEBUG\nx\n#endif\n#else\n'),self.new.replace(b'#if UNITY_EDITOR\n',b'#endif\n')]
        for source in samples:
            with self.subTest(source=source),self.assertRaises(AssertionError):self.review.android_capture_source(source)

    def test_baseline_must_match_immutable_qualified_source_map(self):
        self.proof['qualified_source_utf8']='different baseline';self.proof['qualified_raw_sha256']=self.sha(b'different baseline')
        with self.assertRaisesRegex(AssertionError,'not APK-qualified'):
            self.review.validate_editor_capture_equivalence(self.project,self.proof)

    def test_source_map_current_source_and_other_paths_remain_strict(self):
        self.map.write_text('changed')
        with self.assertRaisesRegex(AssertionError,'Qualified source identity changed'):
            self.review.validate_editor_capture_equivalence(self.project,self.proof)
        self.map.write_text(json.dumps({'files':self.qualified}));self.source.write_bytes(self.new+b'changed')
        with self.assertRaisesRegex(AssertionError,'runtime source changed'):
            self.review.validate_editor_capture_equivalence(self.project,self.proof)
        self.source.write_bytes(self.new)
        with self.assertRaisesRegex(AssertionError,'APK runtime differs:.*Other.cs'):
            self.review.assert_qualified_runtime(self.project,{self.review.EDITOR_CAPTURE_PATH:self.sha(self.new),'Assets/RerunXRUnityClient/Runtime/Other.cs':'changed'},self.qualified,self.proof)
        bad=copy.deepcopy(self.proof);bad['path']='Assets/RerunXRUnityClient/Runtime/Other.cs'
        with self.assertRaisesRegex(AssertionError,'equivalence scope'):
            self.review.validate_editor_capture_equivalence(self.project,bad)

    def test_git_head_baseline_is_admitted_only_if_qualified_bytes_match(self):
        def git(args,**kwargs):
            if args[1:]==['rev-parse','--show-toplevel']:return str(self.repo)+'\n'
            if args[1:]==['rev-parse','HEAD']:return 'a'*40+'\n'
            if args[1]=='show':return self.old
            raise AssertionError(args)
        with mock.patch.object(self.review.subprocess,'check_output',side_effect=git):
            self.assertEqual(self.review.create_editor_capture_equivalence(self.project,self.map)['qualified_raw_sha256'],self.sha(self.old))
            self.map.write_text(json.dumps({'files':{str(self.source):'0'*64}}))
            with self.assertRaisesRegex(AssertionError,'not APK-qualified'):
                self.review.create_editor_capture_equivalence(self.project,self.map)


if __name__=='__main__':unittest.main()
