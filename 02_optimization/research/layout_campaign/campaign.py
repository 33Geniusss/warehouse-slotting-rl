"""Chain two 15-aisle searches from the preceding round-10 winner."""
import argparse
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import numpy as np
import pandas as pd
import torch

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/"simulation/python_tools"))
from search_racks import best_info,record
from dedicated_year import write_days
from dedicated_policy import Policy
from engine import build_engine

from screen import install

ARMS=("channel_only","channel_and_chilled_first")

def winner_of(round_dir):
    win=json.loads((round_dir/"winner.json").read_text())
    parent=round_dir/win["candidate"]
    best=best_info(parent)
    if win["step"]!=best.step or win["sample_index"]!=best.sample_index or abs(float(win["cost"])-float(best.cost))>1e-6:
        raise ValueError(f"Winner and its recorded best layout disagree in {round_dir}")
    return parent

def transform(base,arm):
    groups=base.groupby("aisle").zone.first().tolist()
    assert groups==["Ambient"]*10+["Chilled"]*3+["Frozen"]*2
    assert base.aisle.max()==14 and base.column.max()==31 and len(base)==873
    if arm=="channel_only":
        fresh=install(base,((4,1,10),(12,1,9)))
        if fresh is None:
            raise ValueError("Chosen connectors do not fit the incumbent footprint")
    elif arm=="channel_and_chilled_first":
        fresh=base.copy()
        # Preserve each cabinet's column, face, and within-zone aisle ordering.
        fresh["aisle"]=base.aisle.map({old:new for new,old in enumerate([10,11,12,*range(10),13,14])})
        assert fresh.drop(columns="aisle").equals(base.drop(columns="aisle"))
    else:raise ValueError(arm)
    offset=0 if arm=="channel_only" else 3
    for aisle,block in fresh.groupby("aisle"):
        missing=set(range(1,int(block.column.max())+1))-set(block.column)
        expected={col for col,count in ((4,10),(12,9)) if offset<=aisle<offset+count}
        assert missing==expected and block.zone.nunique()==1
    assert len(fresh)==873 and fresh.column.max()==31 and not fresh.duplicated(["aisle","column","side"]).any()
    return fresh

def prepare(run,parent,workers,exe):
    target=run/"initialization.json"
    if target.is_file():
        saved=json.loads(target.read_text())
        if saved["parent"]!=str(parent) or not np.array_equal(
            np.load(run/"runs/rack_search/initial/12_pickers/best_mapping.npy"), np.load(parent/"best_mapping.npy")
        ):
            raise RuntimeError(f"Existing stage was initialized from a different parent: {run}")
        return
    for part in ("simulation/python_tools","data","runs/rack_search/initial/12_pickers"):
        (run/part).mkdir(parents=True,exist_ok=True)
    shared=ROOT/"simulation"
    for file in (shared/"python_tools").glob("*.py"):
        shutil.copyfile(file,run/"simulation/python_tools"/file.name)
    # engine.py resolves its native directory relative to this arm's own entrypoints.
    for link,dst in ((run/"simulation/cpp_engine",shared/"cpp_engine"),(run/"build",ROOT/"build")):
        if not link.exists():
            if os.name=="nt": shutil.copytree(dst,link)
            else: link.symlink_to(dst,target_is_directory=True)
    basedata=ROOT/"data"; data=run/"data"
    for name in ("trays.csv","orders.csv","tasks.csv","orders.bin","sku_reservations.csv"):
        link=data/name
        if not link.exists(): shutil.copyfile(basedata/name,link)
    source=parent/"geometry"
    transform(pd.read_csv(source/"racks.csv"),run.name).to_csv(data/"racks.csv",index=False)
    base=pd.read_csv(data/"racks.csv"); template=pd.read_csv(basedata/"racks.csv")
    assert len(base)==873 and not base.duplicated(["aisle","side","column"]).any()
    assert base[["rack","type","zone"]].equals(template[["rack","type","zone"]])
    times=pd.read_csv(io.BytesIO(subprocess.check_output([exe,"--input",data,"--slot-times"])))
    trays=pd.read_csv(data/"trays.csv")
    assert np.array_equal(times.rack,base.rack)
    with np.load(basedata/"year.npz") as ar: year=dict(ar)
    year["travel"]=times.roundtrip_s.to_numpy()[year["rack"]]+2*abs((trays.level.to_numpy()+.5)*trays.pitch_mm.to_numpy()/1000-1.2)/.4
    np.savez(data/"year.npz",**year)
    init=run/"runs/rack_search/initial/12_pickers"
    best=best_info(parent)
    shutil.copyfile(parent/"best_mapping.npy",init/"best_mapping.npy")
    shutil.copyfile(parent/"config.json",init/"config.json")
    tasks,ends=Policy(year).tasks(np.load(init/"best_mapping.npy"))
    with tempfile.TemporaryDirectory(dir=run) as td:
        td=Path(td);shutil.copyfile(data/"orders.bin",td/"orders.bin")
        write_days(td/"tasks.bin",tasks,ends)
        # Verify the exact inherited mapping using the old floor before pricing the new floor.
        old=td/"old.csv"
        flags=["--workers",str(workers),"--pick","12","--opportunity-charging","--day-only","--preinstalled"]
        subprocess.run([exe,"--input",source,"--annual-pick-cost",td,"--out",old,*flags],check=True)
        saved=pd.read_csv(parent/"best_daily.csv")
        replay=pd.read_csv(old)
        pd.testing.assert_frame_equal(saved[replay.columns],replay,check_exact=True)
        subprocess.run([exe,"--input",data,"--annual-pick-cost",td,"--out",init/"best_daily.csv",
                        "--workers",str(workers),"--pick","12","--opportunity-charging","--day-only","--preinstalled"],check=True)
    d=pd.read_csv(init/"best_daily.csv")
    assert d.day.tolist()==list(range(365)) and d.complete.sum()==127148
    totals=d.sum();cost=float(totals.busy_ticks/300+10*totals.late5+30*totals.late_deadline)
    row={k:best[k] for k in ("w1","w2","w3")}
    row.update(step=0,sample_index=-2,cost=cost,busy_ticks=int(totals.busy_ticks),
               late5=int(totals.late5),late_deadline=int(totals.late_deadline),seconds=0,reused=0)
    pd.DataFrame([row]).to_csv(init/"layouts.csv",index=False)
    best_info(init)
    record(target,dict(parent=str(parent),parent_original_cost=float(best.cost),
                       starting_cost=cost,late5=int(totals.late5),
                       inherited_weights=[float(best[k]) for k in ("w1","w2","w3")]))
    print(run.name,"initialized",cost,flush=True)

def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--parent-round",type=Path,required=True)
    ap.add_argument("--workers",type=int,default=64)
    a=ap.parse_args();torch.set_num_threads(4)
    parent=winner_of(a.parent_round.resolve())
    exe=build_engine(ROOT/"runs")
    for arm in ARMS:
        run=ROOT/"arms"/arm
        if time.time()+180>=float(os.getenv("QF_END_EPOCH","inf")):return 75
        prepare(run,parent,a.workers,exe)
        final=run/"runs/rack_search/12_pickers/round_10"
        if not (final/"winner.json").exists():
            rc=subprocess.run([sys.executable,"-u",run/"simulation/python_tools/search_racks.py",
                               "--workers",str(a.workers),"--rounds","10"],cwd=run).returncode
            if rc: return rc
        parent=winner_of(final)
    summary={}
    for arm in ARMS:
        r=ROOT/"arms"/arm/"runs/rack_search/12_pickers/round_10"
        winner=json.loads((r/"winner.json").read_text())
        b=best_info(r/winner["candidate"])
        summary[arm]={"cost":float(b.cost),"late5":int(b.late5)}
    record(ROOT/"runs/completed.json",summary)
    return 0
if __name__=="__main__":sys.exit(main())
