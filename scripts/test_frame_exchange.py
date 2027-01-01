"""Run with python -m unittest discover -s scripts -p test_frame_exchange.py."""
import csv
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

from frame_exchange import exchange


class ExchangeTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.path = Path(directory.name) / "test.json"
        self.case = dict(
            nodes=[dict(id=1,x=0,z=0,fix=[1,1,1],load=[0,0,0]),
                   dict(id=2,x=1000,z=0,fix=[0,0,0],load=[0,-1000,0])],
            members=[dict(id=42,a=1,b=2,e_mpa=200000,area_mm2=5000,i_mm4=1e6)])
        self.path.write_text(json.dumps(self.case), encoding="utf-8")
        self.key = hashlib.sha256(self.path.read_bytes()).hexdigest().upper()
        self.expected = self.path.with_suffix(".result.json")

    def csv_files(self, key=None, force=1000, second_id=2):
        nodes = [[1,0,0,0,0,force,1000000], [second_id,0,-5/3,-0.0025,0,0,0]]
        members = [[42,0,1000,1000000,0,-1000,0]]
        for name, rows in (("nodes",nodes), ("members",members)):
            with self.path.with_suffix("."+name+".result.csv").open("w", newline="") as stream:
                for row in rows:
                    csv.writer(stream).writerow([key or self.key, *row])

    @unittest.skipUnless(importlib.util.find_spec("openseespy"), "OpenSeesPy unavailable")
    def test_cantilever(self):
        exchange(self.path)
        result = json.loads(self.expected.read_text())
        self.assertEqual(result["sha256"], self.key)
        self.assertAlmostEqual(result["nodes"][1]["values"][1], -5/3)
        self.assertAlmostEqual(result["nodes"][0]["values"][4], 1000)
        self.assertAlmostEqual(result["members"][0]["forces"][2], 1e6)

    def test_csv_round_trip(self):
        exchange(self.path,"csv")
        with self.path.with_suffix(".nodes.csv").open() as stream:
            self.assertEqual(list(csv.reader(stream))[1][0],self.key)
        self.csv_files()
        exchange(self.path,"Robot")
        self.assertEqual(json.loads(self.expected.read_text())["members"][0]["id"],42)
        with self.assertRaises(FileExistsError):
            exchange(self.path,"SCAD")

    def test_wrong_case_rejected(self):
        self.csv_files(key="wrong")
        with self.assertRaises(ValueError):
            exchange(self.path,"LIRA")

    def test_unbalanced_reactions_rejected(self):
        self.csv_files(force=999)
        with self.assertRaises(ValueError):
            exchange(self.path,"SCAD")

    def test_duplicate_labels_rejected(self):
        self.csv_files(second_id=1)
        with self.assertRaises(ValueError):
            exchange(self.path,"Robot")
