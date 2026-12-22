"""Reconstruct each day's opening cells and night manifest from the FAST_R99 procurement trace."""
import argparse
import heapq
from pathlib import Path

import numpy as np
import pandas as pd

HERE=Path(__file__).resolve().parent
ROOT=HERE.parents[1]
def logical_history(year, trace):
    n=len(year["source_sku"])
    opening=np.zeros((365,n),dtype=bool)
    removed=np.zeros_like(opening)
    added=np.zeros_like(opening)
    offset=0
    for s,quota in enumerate(year["quota"]):
        free=list(range(offset,offset+quota))
        stock=[]
        for day in range(365):
            while stock and stock[0][0]<=day:
                _,cell=heapq.heappop(stock)
                removed[day,cell]=True
                heapq.heappush(free,cell)
            assert removed[day,offset:offset+quota].sum()==trace["expired"][day,s]
            arrivals=int(trace["received"][day,s])+(int(trace["opening_initial"][s]) if day==0 else 0)
            for _ in range(arrivals):
                cell=heapq.heappop(free)
                added[day,cell]=True
                heapq.heappush(stock,(day+int(trace["shelf_life"][s]),cell))
            assert len(stock)==trace["opening"][day,s]
            opening[day,[cell for _,cell in stock]]=True
            for _ in range(trace["served"][day,s]):
                heapq.heappush(free,heapq.heappop(stock)[1])
        offset+=int(quota)
    assert offset==n
    return opening,removed,added

def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--output",type=Path,help="Write inventory files to a new directory. Default: check the packaged files.")
    args=ap.parse_args()
    if args.output: args.output.mkdir(parents=True,exist_ok=False)
    with np.load(ROOT/"02_optimization/data/year.npz") as z: year={k:z[k] for k in ["source_sku","quota","caps"]}
    with np.load(HERE/"casework_supply.npz") as z: trace=dict(z)
    quota=pd.read_csv(ROOT/"02_optimization/data/sku_reservations.csv")
    np.testing.assert_array_equal(quota.sku_id,trace["sku_ids"])
    opening,removed,added=logical_history(year,trace)
    for stage in "ABC":
        mapping=np.load(ROOT/"03_layout_results"/stage/"winner/best_mapping.npy")
        for day in range(365):
            qpath=Path(stage)/"QFData"/f"day_{day:03}"
            dest=(args.output if args.output else HERE.parent/"players")/qpath
            present=np.zeros(len(year["caps"])*16,dtype=np.uint8)
            present[mapping]=opening[day]
            raw=np.packbits(present,bitorder="little").tobytes()
            if args.output:
                dest.mkdir(parents=True,exist_ok=True)
                (dest/"opening.bin").write_bytes(raw)
            else: assert (dest/"opening.bin").read_bytes()==raw,(stage,day)
            if day==364: continue
            masks=np.zeros((len(year["caps"]),2),dtype=np.uint16)
            for k,events in enumerate((removed[day+1],added[day+1])):
                pos=mapping[events]
                np.bitwise_or.at(masks[:,k],pos//16,(1<<(pos%16)).astype(np.uint16))
            trays=np.flatnonzero(masks.any(axis=1))
            manifest=np.column_stack([trays,masks[trays]])
            if args.output:
                np.savetxt(dest/"night.csv",manifest,fmt="%d",delimiter=",",header="tray,expired_mask,received_mask",comments="")
            else: np.testing.assert_array_equal(manifest,pd.read_csv(dest/"night.csv").to_numpy())
        print(stage,"365 openings and 364 night manifests matched" if not args.output else "exported",flush=True)
if __name__=="__main__":
    main()
