"""Compare equally weighted nights using identical duration bins in all three panels."""
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import MaxNLocator
import numpy as np
import pandas as pd

OUT = Path(__file__).resolve().parent
NAMES = ["A   Original 15 aisles", "B   Local cross-aisles added", "C   Cross-aisles relocated with the temperature zones"]
COLORS = ["#476887", "#b56a36", "#007a6c"]


def main():
    frames = []
    for stage in "ABC":
        night = pd.read_csv(OUT.parent / "players" / stage / "nights.csv")
        assert night.day.tolist() == list(range(364))
        assert (night.finish_ticks >= 0).all()
        night["stage"] = stage
        night["duration_min"] = night.finish_ticks / 300
        frames.append(night)
    for df in frames[1:]:
        keys = ["closing_date", "receipt_date", "received_units", "expired_units"]
        pd.testing.assert_frame_equal(frames[0][keys], df[keys])
    data = pd.concat(frames, ignore_index=True)
    data.to_csv(OUT / "nightly_durations.csv", index=False)
    plt.rcParams.update({"axes.unicode_minus":False, "font.size":11, "axes.spines.top":False,
                         "axes.spines.right":False, "axes.spines.left":False})
    bins = np.arange(0, np.ceil(data.duration_min.max()/30)*.5 + .501, .5)
    fig, axes = plt.subplots(3, 1, figsize=(9, 6.9), sharex=True, sharey=True)
    fig.subplots_adjust(left=.10,right=.97,bottom=.12,top=.84,hspace=.31)
    fig.suptitle("How long does replenishment take after closing?",x=.075,y=.97,ha="left",fontsize=21,fontweight="bold")
    fig.text(.077,.895,"Each stage covers 364 nights starting at 18:00. Each bar counts nights in a half-hour interval.",color="#42515a")
    for ax,df,title,color in zip(axes,frames,NAMES,COLORS):
        hours = df.duration_min / 60
        ax.hist(hours,bins=bins,color=color,rwidth=.90)
        ax.set_title(title,loc="left",fontweight="bold",fontsize=12)
        ax.set_axisbelow(True)
        ax.grid(axis="y",alpha=.2)
        ax.yaxis.set_major_locator(MaxNLocator(4,integer=True))
        ax.text(.99,.91,f"Median: {df.duration_min.median():.1f} min",transform=ax.transAxes,
                ha="right",va="top",color=color)
    axes[1].set_ylabel("Nights")
    axes[-1].set(xlabel="Hours from 18:00 until replenishment is complete",xlim=(0,bins[-1]))
    fig.savefig(OUT / "replenishment_duration_distribution.png",dpi=170)
    for frame in frames:
        print(frame.stage.iloc[0],frame.duration_min.agg(["min","mean","median","max"]).to_dict(),
              "p90",frame.duration_min.quantile(.9),"zero",int((frame.duration_min==0).sum()))
    print("Units received, expired:",frames[0][["received_units","expired_units"]].sum().to_dict())


if __name__ == "__main__":
    main()
