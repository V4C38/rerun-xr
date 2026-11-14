"""Reproducible source/notice bindings and preservation of non-MIT data grants."""
import importlib.util
import json
from pathlib import Path
import tempfile
import shutil
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('correction_rights',ROOT/'scripts/stage-correction-rights.py')
rights=importlib.util.module_from_spec(spec);spec.loader.exec_module(rights)


def fixture(directory):
 root=Path(directory);repo=root/'repo';builds=root/'builds';old=root/'old';evidence=root/'evidence';hero=root/'hero'
 mapping={'go2-moving':'hongkong','ur5-hanoi':'hanoi','nuscenes':'nuscenes','hocap':'hocap','openneuro-mri':'mri','mast3r-slam':'mast3r'}
 rows=[dict(id=k,handoff=v,title=k,changes='Selected original samples.',source_url='https://publisher.example/'+k,source_sha256=None if k in ('ur5-hanoi','nuscenes') else 'a'*64) for k,v in mapping.items()]
 rights.write(repo/'preparation/selection-six/catalogue.json',dict(recordings=rows))
 ledger=repo/'preparation/selection-six/rights.json'
 rights.write(ledger,dict(recordings={k:dict(source_license='Unresolved input',remaining_requirements=['Establish source-specific grant']) for k in ('go2-moving','mast3r-slam')}))
 blockers=builds/'rights-blocker-research';blockers.mkdir(parents=True)
 for name in ('hk-exact-version-license.txt','hk-current-pointer-pinned.txt'):shutil.copyfile(ROOT/'tests/fixtures/rights'/name,blockers/name)
 rights.write(blockers/'hk-recording-license-basis.json',dict(source_revision=rights.HK_REVISION,archive_sha256=rights.HK_ARCHIVE_SHA,original_db_sha256='d'*64,license='Apache-2.0',license_basis='Exact repository recording contribution under Apache-2.0; GitHub D.6; no selected-asset exception.',exception_search=dict(data_specific_notice_license_or_exception_found=False)))
 (repo/'licenses').mkdir();shutil.copyfile(ROOT/'licenses/Apache-2.0.txt',repo/'licenses/Apache-2.0.txt')
 for name in ('hongkong','mast3r'):rights.write(old/name/'rights-pending.json',dict(status='pending'))
 for name in ('hocap','mri'):
  rights.write(old/name/'data-notice.json',dict(creator='Original publisher',title=name,source_url='https://publisher.example/'+name,license='CC BY 4.0' if name=='hocap' else 'CC0',license_url='https://creativecommons.org/',original_publisher_notice='Original notice\r\nretained.'))
  path=old/name/('official-license-page.html' if name=='hocap' else 'source-license.json');path.write_text('Publisher declaration')
 card='---\nlicense: cc-by-4.0\n---\n# GNN Constraint-Aware World Model Dataset (v3)\n- **Author:** Texas A&M University\nTechnical usage text.\n## License\nCC BY 4.0 original declaration.\n## Acknowledgements\nOriginal credit.\n'
 path=builds/'hanoi/source/README.md';path.parent.mkdir(parents=True);path.write_text(card)
 required=['Motional AD Inc.','CC BY-NC-SA 4.0','Exceptions for some third-party data','No endorsement','No association','Indemnification','Miscellaneous']
 terms='Object(c.jsxs)("div",{children:['+','.join(json.dumps(v) for v in required)+']})'
 evidence.mkdir();(evidence/'nuscenes-terms.js').write_text(terms);(evidence/'CarConcept-metadata.json').write_text('{"artist":"Original artist"}')
 hero.mkdir();(hero/'Hand.ply').mkdir();(hero/'Hand.ply/license.txt').write_text('Original archive BY3 notice')
 for name in ('camera-source.html','CarConcept-LICENSE.md','CarConcept-trademark.txt'):(hero/name).write_text('Original publisher evidence: '+name)
 brand=repo/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand';brand.mkdir(parents=True)
 for model in ('Go2Robot','BimanualRig','SensorVehicle','HandCaptureRig','MriScanner','ReconstructionCamera'):
  path=brand/(model+'.bytes');path.write_bytes(b'fixture geometry '+model.encode())
  source={'robots/go2_description/urdf/go2_description.urdf':'b'*64} if model=='Go2Robot' else 'c'*64
  rights.write(brand/(model+'-provenance.json'),dict(source_sha256=source,output_sha256=rights.digest(path),source_url='https://publisher.example/model',source='Original source',changes='Exact declared changes'))
  (brand/(model+'-LICENSE.txt')).write_bytes(b'Original supplied notice\r\nNo endorsement.')
 robot_provenance=rights.read(brand/'BimanualRig-provenance.json');indexes={};combined='Original combined robot notice\n'
 for group,folder,label in [('ur5e','ur5e-official','BSD-3-Clause'),('robotiq_2f85','robotiq-2f85','BSD-2-Clause')]:
  path=hero/folder;path.mkdir();(path/'LICENSE').write_text('Verbatim original '+label+' notice.\n')
  rights.write(path/'source-pins.json',dict(files=[dict(path='LICENSE',sha256=rights.digest(path/'LICENSE'))]))
  indexes[group]=rights.digest(path/'source-pins.json');combined+=(path/'LICENSE').read_text()+'\n'
 (hero/'robotiq-2f85/README.md').write_text('Original model-specific BSD-2-Clause declaration')
 robot_provenance.update(license='BSD-3-Clause AND BSD-2-Clause',source_indexes=indexes,source_revision='official-robot-revision',gripper_source_url='https://publisher.example/robotiq',gripper_source_revision='official-gripper-revision',license_urls=['https://opensource.org/license/bsd-3-clause','https://opensource.org/license/bsd-2-clause'])
 rights.write(brand/'BimanualRig-provenance.json',robot_provenance);(brand/'BimanualRig-LICENSE.txt').write_text(combined)
 args=SimpleNamespace(repository=repo,builds=builds,old_handoff=old,evidence=evidence,hero_evidence=hero,handoff=root/'handoff',packages=root/'packages',ledger=ledger)
 return args,rights.digest(builds/'hanoi/source/README.md'),rights.digest(evidence/'nuscenes-terms.js')


class CorrectionRightsTests(unittest.TestCase):
 def test_hanoi_legal_excerpt_retains_entire_licence_and_acknowledgements(self):
  card='---\nlicense: cc-by-4.0\n---\n# GNN Constraint-Aware World Model Dataset (v3)\n- **Author:** Texas A&M University\nTechnical non-legal guide.\n## License\nOriginal licence paragraph.\n## Acknowledgements\nOriginal attribution.\n'
  notice=rights.hanoi_rights_notice(card)
  self.assertIn('license: cc-by-4.0',notice);self.assertIn('Texas A&M University',notice)
  self.assertTrue(notice.endswith(card[card.index('## License'):]))
  self.assertNotIn('Technical non-legal guide',notice)

 def test_metadata_scan_preserves_labelled_third_party_exception(self):
  with tempfile.TemporaryDirectory() as directory:
   root=Path(directory);rights.write(root/'sample.json',[dict(token='source-token',metadata=dict(license='Third-party permission required'))])
   result=rights.metadata_rights_inventory(root)
   self.assertFalse(result['complete_source_metadata'])
   self.assertEqual(result['labelled_rights_or_exceptions'],[dict(path='sample.json/0/metadata/license',value='Third-party permission required')])
   self.assertEqual(result['files'][0]['sha256'],rights.digest(root/'sample.json'))

 def test_static_terms_extraction_preserves_unicode_links_and_excludes_code(self):
  source='''Object(c.jsxs)("div",{className:"not visible",children:["Motional AD Inc.",Object(c.jsx)("h2",{children:"CC BY-NC-SA 4.0"}),"Exceptions for some third-party data","No endorsement","No association","Indemnification","Miscellaneous",Object(c.jsx)("a",{href:"mailto:".concat(n.d),children:n.d}),"Quoted \\\"terms\\\" \\u2122"]});alert("Do not execute")'''
  result=rights.readable_nuscenes_terms(source)
  self.assertIn('Quoted "terms" ™',result)
  self.assertIn('[publisher email link: see official terms page]',result)
  self.assertNotIn('not visible',result);self.assertNotIn('Do not execute',result);self.assertNotIn('className',result)

 def test_staging_preserves_six_models_and_never_clears_unresolved_or_unbound_data(self):
  with tempfile.TemporaryDirectory() as directory:
   args,card_hash,terms_hash=fixture(directory)
   with patch.object(rights,'HANOI_CARD_SHA',card_hash),patch.object(rights,'NUSCENES_TERMS_SHA',terms_hash):ledger=rights.stage(args)
   self.assertEqual(set(ledger['recordings']),set(rights.IDS));self.assertEqual(len(ledger['assets']),6)
   self.assertFalse(ledger['public_release_cleared'])
   for name in ('mast3r-slam','ur5-hanoi','nuscenes'):self.assertFalse(ledger['recordings'][name]['distribution_cleared'])
   self.assertTrue(ledger['recordings']['go2-moving']['distribution_cleared'])
   self.assertEqual(ledger['public_release_blockers'],['mast3r-slam'])
   hk_notice=rights.read(args.handoff/ledger['recordings']['go2-moving']['notice_file'])
   self.assertEqual(hk_notice['license'],'Apache-2.0')
   self.assertIn('Copyright 2025 Dimensional Inc.',hk_notice['original_publisher_notice'])
   self.assertIn('TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION',hk_notice['original_publisher_notice'])
   self.assertTrue(ledger['recordings']['ur5-hanoi']['copyright_license_identified'])
   self.assertIn('CC BY-NC-SA',ledger['recordings']['nuscenes']['source_license'])
   self.assertTrue(any('Adapted Material' in s for s in ledger['recordings']['nuscenes']['conditions']))
   for row in [*ledger['recordings'].values(),*ledger['assets']]:
    self.assertEqual(rights.digest(args.handoff/row['notice_file']),row['evidence_sha256'])
    for evidence in row['publisher_evidence']:self.assertEqual(rights.digest(args.handoff/evidence['file']),evidence['sha256'])
   hand=next(a for a in ledger['assets'] if a['id']=='hero-hand')
   self.assertEqual(hand['source_license'],'CC BY 3.0 (archive-supplied grant)')
   notice=rights.read(args.handoff/hand['notice_file'])
   self.assertEqual(notice['original_publisher_notice'],'Original supplied notice\r\nNo endorsement.')
   robot=next(a for a in ledger['assets'] if a['id']=='hero-workbench')
   robot_notice=rights.read(args.handoff/robot['notice_file'])
   self.assertEqual(robot['source_license'],'BSD-3-Clause AND BSD-2-Clause')
   self.assertEqual(robot_notice['title'],'UR5e with Robotiq 2F-85')
   self.assertIn('Universal Robots',robot_notice['creator']);self.assertIn('Robotiq',robot_notice['creator'])
   for label in ('BSD-3-Clause','BSD-2-Clause'):self.assertIn('Verbatim original '+label+' notice.',robot_notice['original_publisher_notice'])
   self.assertIn('https://publisher.example/robotiq',robot_notice['original_publisher_notice'])
   recording_notice=rights.read(args.handoff/ledger['recordings']['ur5-hanoi']['notice_file'])
   self.assertEqual(recording_notice['creator'],'Texas A&M University; published by ChangChrisLiu')
   self.assertEqual(recording_notice['license'],'CC BY 4.0')

 def test_robot_source_indexes_and_combined_publisher_notices_are_mandatory(self):
  for change in ('source_index','combined_notice'):
   with self.subTest(change=change),tempfile.TemporaryDirectory() as directory:
    args,card_hash,terms_hash=fixture(directory)
    if change=='source_index':(args.hero_evidence/'ur5e-official/source-pins.json').write_text('{}')
    else:(args.repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand/BimanualRig-LICENSE.txt').write_text('Only app MIT notice')
    message='Robot source index mismatch' if change=='source_index' else 'Combined robot notice omitted publisher licence'
    with patch.object(rights,'HANOI_CARD_SHA',card_hash),patch.object(rights,'NUSCENES_TERMS_SHA',terms_hash),self.assertRaisesRegex(ValueError,message):rights.stage(args)

 def test_hk_exact_archive_licence_and_exception_basis_are_mandatory(self):
  for change in ('license','pointer','exception'):
   with self.subTest(change=change),tempfile.TemporaryDirectory() as directory:
    args,card_hash,terms_hash=fixture(directory);root=args.builds/'rights-blocker-research'
    if change=='license':(root/'hk-exact-version-license.txt').write_text('Unrelated repo MIT notice')
    elif change=='pointer':(root/'hk-current-pointer-pinned.txt').write_text('Wrong original archive')
    else:
     path=root/'hk-recording-license-basis.json';basis=rights.read(path);basis['exception_search']['data_specific_notice_license_or_exception_found']=True;rights.write(path,basis)
    message='HK repository licence basis changed' if change=='exception' else 'Pinned publisher evidence changed'
    with patch.object(rights,'HANOI_CARD_SHA',card_hash),patch.object(rights,'NUSCENES_TERMS_SHA',terms_hash),self.assertRaisesRegex(ValueError,message):rights.stage(args)

 def test_publisher_tampering_and_stale_model_output_rejected(self):
  with tempfile.TemporaryDirectory() as directory:
   args,card_hash,terms_hash=fixture(directory)
   path=args.builds/'hanoi/source/README.md';path.write_text('Different licence')
   with patch.object(rights,'HANOI_CARD_SHA',card_hash),self.assertRaisesRegex(ValueError,'publisher evidence changed'):rights.stage(args)
  with tempfile.TemporaryDirectory() as directory:
   args,card_hash,terms_hash=fixture(directory)
   path=args.repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand/SensorVehicle.bytes';path.write_bytes(b'Changed model')
   with patch.object(rights,'HANOI_CARD_SHA',card_hash),patch.object(rights,'NUSCENES_TERMS_SHA',terms_hash),self.assertRaisesRegex(ValueError,'Model/provenance output mismatch'):rights.stage(args)

 def test_actual_package_binding_rejects_stale_source(self):
  with tempfile.TemporaryDirectory() as directory:
   packages=Path(directory);path=packages/'ur5-hanoi/manifest.json';rights.write(path,dict(source_sha256='a'*64))
   bound=rights.source_binding(dict(id='ur5-hanoi',source_sha256=None),packages)
   self.assertEqual(bound['source_sha256'],'a'*64);self.assertEqual(bound['replay_manifest_sha256'],rights.digest(path))
   with self.assertRaisesRegex(ValueError,'Catalogue/package source mismatch'):rights.source_binding(dict(id='ur5-hanoi',source_sha256='b'*64),packages)


if __name__=='__main__':unittest.main()
