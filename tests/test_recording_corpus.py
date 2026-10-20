"""Storage safety regressions; these tiny databases are not demo evidence."""
from contextlib import closing
from importlib.util import module_from_spec, spec_from_file_location
import json
from pathlib import Path
import sqlite3
import tempfile
import unittest

spec = spec_from_file_location('corpus', Path(__file__).parents[1] / 'scripts/recording-corpus.py')
corpus = module_from_spec(spec)
spec.loader.exec_module(corpus)


class CorpusSafety(unittest.TestCase):
    def test_inventory_is_read_only_and_quotes_stream_names(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / 'recording.db'
            with closing(sqlite3.connect(source)) as db:
                db.execute('CREATE TABLE _streams(name TEXT, config TEXT)')
                db.execute('INSERT INTO _streams VALUES (?,?)', ('sensor "raw"',json.dumps({'codec_id':'test'})))
                db.execute('CREATE TABLE "sensor ""raw"""(ts REAL)')
                db.executemany('INSERT INTO "sensor ""raw""" VALUES (?)', [(1.,),(2.,)])
                db.commit()
            before, modified = source.read_bytes(), source.stat().st_mtime_ns
            report = corpus.inventory(source)
            self.assertEqual(report['streams'][0]['count'], 2)
            self.assertEqual(report['streams'][0]['first_ts'], 1.)
            self.assertEqual(report['acceptance'], 'not_run')
            self.assertEqual(source.read_bytes(), before)
            self.assertEqual(source.stat().st_mtime_ns, modified)
            self.assertFalse(Path(str(source)+'-wal').exists())
            self.assertFalse(Path(str(source)+'-shm').exists())

    def test_active_wal_is_refused_instead_of_silently_omitted(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / 'active.db'
            with closing(sqlite3.connect(source)) as db:
                db.execute('PRAGMA journal_mode=WAL')
                db.execute('CREATE TABLE _streams(name TEXT, config TEXT)')
                db.commit()
                with self.assertRaisesRegex(ValueError, 'nonempty WAL'):
                    corpus.inventory(source)


if __name__ == '__main__':
    unittest.main()
