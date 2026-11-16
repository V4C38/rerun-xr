#!/usr/bin/env python3
"""Compatibility entry point for the current attributed research-vehicle relief mesh.

Regenerate the full material-preserving model with prepare-research-vehicle.py.
This entry point preserves that result rather than restoring retired car assets.
"""
import argparse,importlib.util,json
from pathlib import Path
_spec=importlib.util.spec_from_file_location('intro_models',Path(__file__).with_name('prepare-six-intro-models.py'))
_module=importlib.util.module_from_spec(_spec);_spec.loader.exec_module(_module)
def build(cache,Model,normals):
 model,features=_module.car_model(cache)
 return Model(model.vertices,model.normals,model.colors,model.indices,model.provenance),features
def main():
 p=argparse.ArgumentParser();p.add_argument('--cache',type=Path,required=True);p.add_argument('--output',type=Path,default=Path(__file__).resolve().parents[1]/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');args=p.parse_args()
 model,features=_module.car_model(args.cache);model.save(args.output/'SensorVehicle.bytes',features)
 (args.output/'SensorVehicle-LICENSE.txt').write_bytes((args.output/'ResearchVehicle/LICENSE.txt').read_bytes())
 print(json.dumps(dict(result='passed',source=model.provenance['source'])))
if __name__=='__main__':main()
