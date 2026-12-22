"""Rebuild the native simulator, then compare 1,095 day records with the archived winners."""
import argparse
import json
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
import pandas as pd
import torch

ROOT=Path(__file__).resolve().parent
RESULTS=ROOT.parent/"03_layout_results"
sys.path.insert(0,str(ROOT/"simulation/python_tools"))
from engine import build_engine
from dedicated_policy import Policy
from dedicated_year import write_days

def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--workers",type=int,default=8)
    args=ap.parse_args()
    torch.set_num_threads(2)
    with np.load(ROOT/"data/year.npz") as ar: data=dict(ar)
    policy=Policy(data)
    with tempfile.TemporaryDirectory() as temp:
        work=Path(temp);binary=build_engine(work)
        shutil.copyfile(ROOT/"data/orders.bin",work/"orders.bin")
        for stage in pd.read_csv(RESULTS/"stage_summary.csv").itertuples():
            s=RESULTS/stage.stage
            best=s/"winner";mapping=np.load(best/"best_mapping.npy")
            assert mapping.shape == (41924,) and np.unique(mapping).size == 41924
            tasks,edges=policy.tasks(mapping)
            write_days(work/"tasks.bin",tasks,edges)
            csv=work/"daily.csv"
            subprocess.run([binary,"--input",best/"geometry","--annual-pick-cost",work,"--out",csv,
                "--workers",str(args.workers),"--pick","12","--opportunity-charging","--day-only","--preinstalled"],check=True)
            d=pd.read_csv(csv)
            pd.testing.assert_frame_equal(d,pd.read_csv(best/"best_daily.csv"),check_exact=True)
            cost=d.busy_ticks.sum()/300+10*d.late5.sum()+30*d.late_deadline.sum()
            assert len(d)==365 and round(cost,2)==stage.annual_cost
            for rnd in range(1,11):
                r=s/"rounds"/f"round_{rnd:02}"
                plan=json.loads((r/"plan.json").read_text())["candidates"]
                win=json.loads((r/"winner.json").read_text())
                assert len(plan)==len(win["results"])==9 and min(x["cost"] for x in win["results"])==win["cost"]
            assert win["candidate"] == stage.winner and abs(win["cost"] - cost) < 1e-6
            print(f"{stage.stage}: 365 days agree, annual cost {cost:,.2f}",flush=True)
if __name__=="__main__":
    main()
