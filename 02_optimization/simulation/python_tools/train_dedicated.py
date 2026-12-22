"""Train lognormal REINFORCE weights on full historical years, on the allocated CPU workers."""
import argparse
import shutil
from pathlib import Path

import csv
import json
import os
import subprocess
import time
from tempfile import TemporaryDirectory

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
import torch

from dedicated_policy import Policy
from dedicated_year import DATA, ROOT, write_days
from engine import build_engine

SAMPLES = 8
SIGMA, RATE, SEED = .40, .035, 6202


def append(path,row):
    new=not path.is_file()
    with path.open("a",newline="",encoding="utf-8") as f:
        w=csv.DictWriter(f,fieldnames=list(row))
        if new:
            w.writeheader()
        w.writerow(row)


def plot(RUN):
    rows=pd.read_csv(RUN/"layouts.csv")
    ev=rows[rows.sample_index>=0]
    base=rows.iloc[0].cost
    fig,ax=plt.subplots(figsize=(8,4.5),layout="constrained")
    ax.axhline(base,ls="--",color="#666",label="Initial layout")
    if len(ev):
        x=ev.step+(ev.sample_index+1)/SAMPLES-1
        ax.scatter(x,ev.cost,s=7,color="#b2c7d8",label="Sampled annual cost")
        ax.plot(x,np.minimum(base,ev.cost.cummin()),color="#176b4c",label="Best full-year cost")
        stats=ev.groupby("step").cost.agg(["mean","size"])
        full=stats[stats["size"]==SAMPLES]
        ax.plot(full.index,full["mean"],color="#266aa0",label="8-layout mean")
    ax.set(xlabel="Policy update",ylabel="Annual cost (equivalent minutes)",title="Dedicated storage - full-year daytime replay")
    ax.ticklabel_format(style="plain",axis="y",useOffset=False)
    ax.legend(fontsize=8)
    fig.savefig(RUN/"cost_curve.tmp.png",dpi=140)
    plt.close(fig)
    os.replace(RUN/"cost_curve.tmp.png",RUN/"cost_curve.png")


def verify_day(binary,folder,data,tasks,ends,batch,run,flags):
    # Compare the packed fast path against the project's normal CSV replay.
    with TemporaryDirectory(dir=run) as tmp:
        from pathlib import Path
        import shutil
        p=Path(tmp)
        for name in ("racks.csv","trays.csv"):
            shutil.copyfile(folder/name,p/name)
        orders=pd.DataFrame(data["orders"][:data["order_ends"][1]])
        orders["release"]=orders["release"]/5
        orders["bag"]=orders["bag"]/5
        orders[["order","release","units","missing","delivery","bag"]].to_csv(p/"orders.csv",index=False)
        pd.DataFrame(tasks[:ends[1]]).to_csv(p/"tasks.csv",index=False)
        subprocess.run([binary,"--input",p,"--out",p/"out",*flags],check=True)
        metrics=pd.read_csv(p/"out/metrics.csv").query("phase=='day'").set_index("metric").value
        complete=int(metrics.complete_orders)
        n=int(metrics.orders)
        expected=(round(metrics.vehicle_busy_h*18000),complete,
                  complete-round(n*metrics.ots5_pct/100),complete-round(n*metrics.ontime_pct/100))
        assert expected==tuple(batch.iloc[0][["busy_ticks","complete","late5","late_deadline"]])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pickers", type=int, required=True, choices=(12,))
    parser.add_argument("--steps", type=int, required=True, help="Total completed updates to reach")
    parser.add_argument("--workers", type=int, default=8)
    parser.add_argument("--output", type=Path, help="Training directory (default: runs/<fleet>_pickers)")
    parser.add_argument("--from-snapshot", action="store_true", help="Seed an empty run from the submitted checkpoint")
    parser.add_argument("--rack-trial", type=Path, help="Generated geometry, warm start and round seed")
    args = parser.parse_args()
    STEPS, WORKERS = args.steps, args.workers
    RUN = (args.output or ROOT/"runs"/f"{args.pickers}_pickers").resolve()
    if min(STEPS, WORKERS) < 1:
        parser.error("Steps and workers must be positive")
    for protected in (ROOT/"experiments", DATA):
        if RUN == protected or protected in RUN.parents:
            parser.error("Choose a working directory outside the submitted snapshots and inputs")
    RUN.mkdir(parents=True, exist_ok=True)
    if args.rack_trial and os.name == "posix":
        import fcntl
        lock_path = RUN / ".training.lock"
        inherited = os.getenv("QF_TRIAL_LOCK_FD")
        if inherited is not None:
            if not os.path.samestat(os.fstat(int(inherited)), lock_path.stat()):
                raise RuntimeError("Inherited lock belongs to a different candidate")
        else:
            trial_lock = lock_path.open("a+")
            fcntl.flock(trial_lock, fcntl.LOCK_EX)
        steps_file = RUN / "steps.csv"
        if steps_file.is_file() and steps_file.stat().st_size and int(pd.read_csv(steps_file).step.max()) >= STEPS:
            return
    if args.from_snapshot:
        if any(RUN.iterdir()):
            parser.error("--from-snapshot requires an empty output directory")
        snapshot = ROOT/"experiments"/f"{args.pickers}_pickers"
        for name in ("config.json","policy.pt","layouts.csv","steps.csv","best_daily.csv","best_cells.csv","best_mapping.npy","cost_curve.png"):
            if name != "cost_curve.png" or (snapshot/name).exists():
                shutil.copy2(snapshot/name, RUN/name)
    if (RUN/"config.json").is_file():
        if json.loads((RUN/"config.json").read_text())["pick_robots"] != args.pickers:
            parser.error("The run directory belongs to the other fleet")
    FLAGS = ["--pick",str(args.pickers),"--opportunity-charging","--day-only","--preinstalled"]
    torch.set_num_threads(min(WORKERS,4))
    binary=build_engine(RUN)
    folder=DATA
    initial = np.ones(3)
    seed = SEED
    trial = None
    if args.rack_trial:
        folder = args.rack_trial
        trial = json.loads((folder/"trial.json").read_text())
        initial = np.asarray(trial["weights"], dtype=float)
        seed = trial["seed"]
    packed=RUN/"replay_inputs"
    packed.mkdir(exist_ok=True)
    shutil.copyfile(DATA/"orders.bin",packed/"orders.bin")
    if not (DATA/"year.npz").is_file():
        raise FileNotFoundError(DATA/"year.npz")
    with np.load(DATA/"year.npz") as source:
        data=dict(source)
    if trial:
        data["travel"] = np.load(folder/"travel.npy")
    policy=Policy(data)
    if trial:
        policy.scales = np.asarray(trial["scales"])
    print("CPU workers:",WORKERS,"fixed feature scales:",policy.scales,flush=True)
    mu=torch.tensor(np.log(initial),device="cpu",dtype=torch.float64,requires_grad=True)
    opt=torch.optim.Adam([mu],lr=RATE)
    rng=torch.Generator(device="cpu").manual_seed(seed)
    checkpoint=RUN/"policy.pt"
    last=0
    if checkpoint.exists():
        state=torch.load(checkpoint,weights_only=False,map_location="cpu")
        mu.data.copy_(state["mu"])
        opt.load_state_dict(state["opt"])
        rng.set_state(state["rng"])
        last=state["step"]
    best_cost = float("inf")
    best_mapping = None
    best_metrics = None
    elapsed={}
    if (RUN/"layouts.csv").exists():
        log = RUN/"layouts.csv"
        rows = pd.read_csv(log, float_precision="round_trip")
        if "mapping" in rows:
            rows = rows.drop(columns="mapping")
            rows.to_csv(log.with_suffix(".tmp"), index=False)
            log.with_suffix(".tmp").replace(log)
        for r in rows.to_dict("records"):
            elapsed[r["step"],r["sample_index"]]=r
        if not rows.empty:
            best_metrics = rows.loc[rows.cost.idxmin()]
            best_cost = float(best_metrics.cost)
            best_mapping = np.load(RUN/"best_mapping.npy")
    cfg=dict(steps=STEPS,workers=WORKERS,layouts=SAMPLES,days=365,device="cpu",
             seed=seed,sigma=SIGMA,adam_lr=RATE,feature_scales=policy.scales.tolist(),
             daytime_only=True, charging=True,pick_robots=args.pickers,bagging_stations=2)
    (RUN/"config.json").write_text(json.dumps(cfg,indent=2))
    for step in range(last+1,STEPS+1):
        if time.time() + 150 >= float(os.getenv("QF_END_EPOCH","inf")):
            print("Yielding at complete checkpoint before allocation deadline",flush=True)
            return
        start=time.perf_counter()
        z=mu.detach()+SIGMA*torch.randn((SAMPLES,3),generator=rng,device="cpu",dtype=mu.dtype)
        actions=z.exp().cpu().numpy()
        costs=[]
        prior_elapsed=0.
        for sample in (range(-2 if trial else -1,SAMPLES) if step==1 else range(SAMPLES)):
            key=(0,sample) if sample<0 else (step,sample)
            weights=initial if sample<0 else actions[sample]
            if key in elapsed:
                old=elapsed[key]
                assert np.allclose(weights,[old["w1"],old["w2"],old["w3"]])
                if sample>=0:
                    costs.append(old["cost"])
                    prior_elapsed+=old["seconds"]
                continue
            clock=time.perf_counter()
            mapping=np.load(folder/"parent_mapping.npy") if sample == -2 else policy.build(weights)
            hit = best_mapping is not None and np.array_equal(mapping, best_mapping)
            if not hit:
                tasks,ends=policy.tasks(mapping)
                write_days(packed/"tasks.bin",tasks,ends)
                totals=RUN/"latest_daily.csv"
                print(f"Replaying step {key[0]}, sample {sample+1}, 365 days on {WORKERS} CPU workers",flush=True)
                subprocess.run([binary,"--input",folder,"--annual-pick-cost",packed,"--out",totals,
                                "--workers",str(WORKERS),*FLAGS],check=True)
                daily=pd.read_csv(totals)
                assert list(daily.day)==list(range(365)) and daily.complete.sum()==np.count_nonzero(data["orders"]["missing"]==0)
                if sample<0:
                    verify_day(binary,folder,data,tasks,ends,daily,RUN,FLAGS)
                ticks,late5,late_deadline=map(int,daily[["busy_ticks","late5","late_deadline"]].sum())
                cost=ticks/300+10*late5+30*late_deadline
                if cost < best_cost:
                    np.save(RUN/"best_mapping.npy",mapping)
                    pd.DataFrame(dict(sku=np.repeat(pd.read_csv(
                        DATA/"sku_reservations.csv").sku_id,data["quota"]),
                        tray=mapping//16,cell=mapping%16)).sort_values(["tray","cell"]).to_csv(RUN/"best_cells.csv",index=False)
                    daily.to_csv(RUN/"best_daily.csv",index=False)
            else:
                cost,ticks,late5,late_deadline=(best_metrics[k] for k in ("cost","busy_ticks","late5","late_deadline"))
            row=dict(step=key[0],sample_index=sample,w1=weights[0],w2=weights[1],w3=weights[2],
                     cost=cost,busy_ticks=ticks,late5=late5,late_deadline=late_deadline,
                     reused=int(hit),seconds=time.perf_counter()-clock)
            append(RUN/"layouts.csv",row)
            if cost < best_cost:
                best_cost, best_mapping, best_metrics = cost, mapping.copy(), row
            print(f"Measured {key}: cost {cost:.2f}, {row['seconds']:.1f} seconds",flush=True)
            if sample==SAMPLES-1 and (step==1 or step%10==0):
                plot(RUN)
            if sample<0:
                start=time.perf_counter()
            else:
                costs.append(cost)
        c=torch.as_tensor(costs,device="cpu",dtype=mu.dtype)
        advantage=(c.sum()-c)/(SAMPLES-1)-c
        logp=-((z-mu)**2).sum(1)/(2*SIGMA**2)
        loss=-(advantage*logp).mean()
        opt.zero_grad()
        loss.backward()
        opt.step()
        weights=mu.detach().exp().cpu().tolist()
        secs=time.perf_counter()-start+prior_elapsed
        state=dict(step=step,mu=mu.detach().cpu(),opt=opt.state_dict(),rng=rng.get_state())
        torch.save(state,RUN/"policy.tmp")
        os.replace(RUN/"policy.tmp",checkpoint)
        append(RUN/"steps.csv",dict(step=step,seconds=secs,mean_cost=np.mean(costs),min_cost=min(costs),
                                    best_cost=best_cost,loss=loss.item(),
                                    w1=weights[0],w2=weights[1],w3=weights[2]))
        print(f"Updated {step}/{STEPS}, {secs:.1f} s, mean {np.mean(costs):.2f}",flush=True)


if __name__=="__main__":
    main()
