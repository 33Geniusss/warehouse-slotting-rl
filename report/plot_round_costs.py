"""Rebuild the three stage curves from the archived annual evaluations."""

import json
from pathlib import Path

import matplotlib.pyplot as plt
from matplotlib.ticker import MaxNLocator, StrMethodFormatter
import numpy as np
import pandas as pd


HERE = Path(__file__).resolve().parent
RESULTS = HERE.parent / "03_layout_results"
plt.rcParams["font.sans-serif"] = ["DejaVu Sans"]
fig, axes = plt.subplots(3, 1, figsize=(7.4, 7.3), sharex=True, layout="constrained")

for stage, color, ax in zip("ABC", ["#255780", "#975019", "#187463"], axes):
    folder = RESULTS / stage
    layouts = pd.read_csv(folder / "layouts_all_rounds.csv.gz")
    updates = pd.read_csv(folder / "steps_all_rounds.csv.gz")
    baseline = layouts.query("round == 1 and candidate == '0_incumbent' and sample_index == -2").cost.item()
    endpoints = [baseline]
    xs, ys = [0], [baseline]
    for rnd in range(1, 11):
        samples = layouts[layouts["round"] == rnd]
        initial = samples[samples.step == 0].cost.min()
        per_step = updates[updates["round"] == rnd].groupby("step").best_cost.min()
        winner = json.loads((folder / f"rounds/round_{rnd:02}/winner.json").read_text())
        assert list(per_step.index) == list(range(1, 101))
        assert np.isclose(per_step.iloc[-1], winner["cost"], rtol=0, atol=1e-6)
        # A narrow interval at the start of each round represents its initial evaluations.
        xs.extend(rnd - 1 + np.arange(1, 102) / 101)
        ys.extend([initial, *per_step])
        endpoints.append(winner["cost"])

    ax.step(xs, np.asarray(ys) / 1000, where="post", color=color, linewidth=1.5)
    ax.scatter(range(1, 11), np.asarray(endpoints[1:]) / 1000, s=25, color=color, zorder=3)
    ax.scatter(0, baseline / 1000, s=30, facecolor="white", edgecolor=color, zorder=3)
    ax.set_title(f"Stage {stage}     {baseline:,.2f} → {endpoints[-1]:,.2f}", loc="left", fontsize=11)
    ax.set_ylabel("Cost (1,000 equiv. min)")
    ax.yaxis.set_major_locator(MaxNLocator(nbins=4))
    ax.yaxis.set_major_formatter(StrMethodFormatter("{x:g}"))
    ax.set_xticks(range(11))
    ax.grid(alpha=.22, linewidth=.65)
    ax.set_axisbelow(True)
    ax.spines[["top", "right"]].set_visible(False)
    ax.margins(x=.02, y=.13)

axes[-1].set_xlabel("Cabinet search round (0 = stage starting point)")
fig.savefig(HERE / "round_costs.png", dpi=240)
