#!/usr/bin/env python3
"""Compatibility entry point for the current downloaded compact vehicle.

The former Kenney proxy was replaced after visual review. Keep old automation
from accidentally restoring it: all preparation now delegates to the pinned,
detailed compact hatchback, retaining the SensorVehicle resource identity.
"""
import importlib.util
from pathlib import Path
_spec=importlib.util.spec_from_file_location('compact_vehicle',Path(__file__).with_name('prepare-compact-vehicle.py'))
_module=importlib.util.module_from_spec(_spec);_spec.loader.exec_module(_module)
build=_module.build
if __name__=='__main__':_module.main()
