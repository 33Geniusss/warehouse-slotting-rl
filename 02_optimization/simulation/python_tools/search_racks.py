"""Run 10 cabinet-search rounds for the 12-picker fleet, preserving all inner and outer winners."""
import argparse
import io
import json
import os
import shutil
import subprocess
import sys
import time
import tempfile
from pathlib import Path

import numpy as np
import pandas as pd
import torch

from dedicated_policy import Policy
from dedicated_year import DATA, ROOT
from engine import build_engine
from rack_moves import propose, relocate


def record(path, value):
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent, delete=False) as tmp:
        json.dump(value, tmp, indent=2)
    Path(tmp.name).replace(path)


def best_info(folder):
    hist = pd.read_csv(folder/"layouts.csv", float_precision="round_trip")
    best = hist.loc[hist.cost.idxmin()]
    return best


def plan_round(root, base, parent, binary, year, fleet, rnd):
    with (root/".plan.lock").open("a+") as lock:
        if os.name == "posix":
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX)
        if not (root/"plan.json").exists():
            _generate_plan(root, base, parent, binary, year, fleet, rnd)


def _generate_plan(root, base, parent, binary, year, fleet, rnd):
    parent_map = np.load(parent/"best_mapping.npy")
    best = best_info(parent)
    racks = pd.read_csv(base/"racks.csv")
    times = pd.read_csv(io.BytesIO(subprocess.check_output([binary,"--input",base,"--slot-times"]))).roundtrip_s.to_numpy()
    tasks, _ = Policy(year).tasks(parent_map)
    seed = 6202 + 100*rnd
    moves = [("incumbent", ())] + propose(racks,tasks,year,times,seed+fleet)
    initial_weights = [float(best[k]) for k in ("w1","w2","w3")]
    scales = json.loads((parent/"config.json").read_text())["feature_scales"]
    tray = pd.read_csv(DATA/"trays.csv")
    lift = 2*abs((tray.level.to_numpy()+.5)*tray.pitch_mm.to_numpy()/1000-1.2)/.4
    layouts = []
    plan = []
    for index,(kind,ids) in enumerate(moves):
        geometry = root/f"{index}_{kind}"/"geometry"
        geometry.mkdir(parents=True,exist_ok=True)
        moved = relocate(racks,ids) if ids else racks
        cabinet_types = moved.sort_values(["aisle","column","side"]).type.tolist()
        if cabinet_types in layouts:
            raise ValueError("Repeated cabinet layout")
        layouts.append(cabinet_types)
        moved.to_csv(geometry/"racks.csv",index=False)
        for name in ("trays.csv","orders.csv","tasks.csv"):
            shutil.copyfile(DATA/name,geometry/name)
        loc = ["aisle","column","side"]
        time_by_location = racks[loc].copy()
        time_by_location["seconds"] = times
        slot_time = moved[loc].merge(time_by_location,on=loc,validate="one_to_one",sort=False).seconds.to_numpy()
        travel = slot_time[year["rack"]] + lift
        if not ids and rnd == 1:
            np.testing.assert_allclose(travel,year["travel"],rtol=0,atol=1e-8)
        np.save(geometry/"travel.npy",travel)
        np.save(geometry/"parent_mapping.npy",parent_map)
        record(geometry/"trial.json",dict(weights=initial_weights,seed=seed,scales=scales))
        plan.append(dict(candidate=geometry.parent.name, family=kind, rack_ids=ids))
    record(root/"plan.json",dict(fleet=fleet,round=rnd,parent_cost=float(best.cost),candidates=plan))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--workers",type=int,default=64)
    parser.add_argument("--rounds", type=int, choices=range(1, 11), default=10, help="Total completed outer rounds to reach")
    parser.add_argument("--output",type=Path,default=ROOT/"runs"/"rack_search")
    args=parser.parse_args()
    out=args.output.resolve()
    out.mkdir(parents=True,exist_ok=True)
    torch.set_num_threads(min(args.workers,4))
    binary=build_engine(out)
    with np.load(DATA/"year.npz") as f:
        year=dict(f)
    fleet = 12
    for rnd in range(1,args.rounds+1):
        fleetdir=out/f"{fleet}_pickers"
        root=fleetdir/f"round_{rnd:02}"
        if (root/"winner.json").exists():
            continue
        root.mkdir(parents=True,exist_ok=True)
        base=DATA
        parent=out/"initial"/f"{fleet}_pickers"
        if not parent.exists():
            parent=ROOT/"experiments"/f"{fleet}_pickers"
        if rnd>1:
            previous=fleetdir/f"round_{rnd-1:02}"
            parent=previous/json.loads((previous/"winner.json").read_text())["candidate"]
            base=parent/"geometry"
        if not (root/"plan.json").exists():
            plan_round(root,base,parent,binary,year,fleet,rnd)
        plan=json.loads((root/"plan.json").read_text())
        results=[]
        for entry in plan["candidates"]:
            run=root/entry["candidate"]
            def steps():
                path=run/"steps.csv"
                return int(pd.read_csv(path).step.max()) if path.exists() else 0
            if steps()<100:
                if time.time()+160 >= float(os.getenv("QF_END_EPOCH","inf")):
                    return 75
                print(f"ROUND {rnd} fleet {fleet} candidate {run.name}, starting at {steps()}",flush=True)
                with (run/"training.log").open("a",encoding="utf-8") as log:
                    subprocess.run([sys.executable,"-u",Path(__file__).with_name("train_dedicated.py"),
                                    "--pickers",str(fleet),"--workers",str(args.workers),"--steps","100",
                                    "--rack-trial",run/"geometry","--output",run],stdout=log,stderr=subprocess.STDOUT,check=True)
            if steps()!=100:
                return 75
            best=best_info(run)
            results.append(dict(candidate=run.name,cost=float(best.cost),step=int(best.step),
                                sample_index=int(best.sample_index)))
        winner=min(results,key=lambda x:x["cost"])
        if results[0]["cost"]>plan["parent_cost"]+1e-6:
            raise ValueError("Incumbent replay failed to retain previous best")
        record(root/"winner.json",dict(**winner,results=results))
        print(f"WINNER {rnd} fleet {fleet}: {winner}",flush=True)
    return 0


if __name__=="__main__":
    sys.exit(main())
