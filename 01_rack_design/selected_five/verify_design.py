"""Verify the fixed-rack volume optimum for the Casework 2 FAST_R99 tray design.

Run with Python, numpy and pandas from any working directory. The two original
input files are read from the packaged inputs directory. The certificate
contains one numeric dual price per SKU. Its validity is checked directly below;
no optimization solver, random seeds or trust in the price generator is needed.
All input dimensions are in mm after conversion, and volume is in litres.
"""
from itertools import combinations, product
from pathlib import Path

import numpy as np
import pandas as pd


HERE = Path(__file__).resolve().parent
DATA = HERE.parent / "inputs"
TYPES = [(4, 4, 180), (4, 2, 260), (2, 3, 280), (2, 2, 300), (2, 1, 310)]
BASELINE = [(3, 3, 310), (2, 2, 310), (2, 1, 310)]
ZONES = ["Ambient", "Chilled", "Frozen"]
TOL = 1e-5  # litres, only for floating-point bound comparisons

sku = pd.read_csv(DATA / "QF_Facility_SKU_Master.csv").set_index("sku_id")
stock = (pd.read_csv(DATA / "FAST_R99.csv")
         .pivot(index="effective_day", columns="sku_id", values="target_stock_units")
         .loc[:, sku.index])
assert stock.shape == (112, 2000) and stock.notna().all().all()
daily = stock.to_numpy(dtype=np.int64)
zone = sku.temperature_zone.to_numpy()
footprint = np.sort(np.rint(sku[["unit_width_cm", "unit_depth_cm"]].to_numpy() * 10)
                    .astype(int), axis=1) + 10
item_height = np.rint(sku.unit_height_cm.to_numpy() * 10).astype(int) + 10

# Regular grids only. Larger row/column counts cannot fit a single SKU.
keys, feasible, capacity, layer_litres = [], [], [], []
minimum_side = footprint.min()
for cols, rows in product(range(1, 580 // minimum_side + 1),
                          range(1, 380 // minimum_side + 1)):
    x = (580 - (cols - 1) * 4) // cols
    y = (380 - (rows - 1) * 4) // rows
    fits_xy = (footprint <= sorted((x, y))).all(axis=1)
    for height in range(10, 311, 10):
        fits = fits_xy & (item_height <= height)
        if fits.any():
            keys.append((cols, rows, height))
            feasible.append(fits)
            capacity.append(cols * rows)
            layer_litres.append(600 * 400 * (height + 30) / 1e6)
fits = np.array(feasible).T
capacity = np.array(capacity)
layer_litres = np.array(layer_litres)
cell_litres = layer_litres / capacity


def size_racks(selection):
    """Assign to smallest fitting cell volume, then size each dedicated rack pool."""
    js = sorted(selection, key=lambda j: (cell_litres[j], keys[j]))
    choices = np.where(fits[:, js], cell_litres[js], np.inf)
    if not np.isfinite(choices.min(axis=1)).all():
        return np.inf, np.inf, None, None
    assigned = choices.argmin(axis=1)
    peaks = np.zeros((len(ZONES), len(js)), dtype=int)
    occupied = np.zeros(len(daily))
    for z, label in enumerate(ZONES):
        for t, j in enumerate(js):
            units = daily[:, (zone == label) & (assigned == t)].sum(axis=1)
            trays = (units + capacity[j] - 1) // capacity[j]
            peaks[z, t] = trays.max()
            occupied += trays * layer_litres[j]
    return float((peaks * layer_litres[js]).sum()), occupied.mean(), peaks, assigned


selected = [keys.index(k) for k in TYPES]
upper, avg_volume, peak_trays, assigned = size_racks(selected)
baseline = size_racks([keys.index(k) for k in BASELINE])[0]
mapping = pd.read_csv(HERE / "sku_tray_assignment.csv").set_index("sku_id")
assert (mapping.loc[sku.index, "tray_type"].to_numpy() == np.array(list("ABCDE"))[assigned]).all()

# For any design, a fixed rack in each temperature zone must cover every day's
# target stock. One witness day per zone gives a lower bound for every design.
witness_units = np.zeros(len(sku))
witness_days = []
reference_cell = cell_litres[np.array(selected)[assigned]]
for label in ZONES:
    mask = zone == label
    day = (daily[:, mask] @ reference_cell[mask]).argmax()
    witness_units[mask] = daily[day, mask]
    witness_days.append(stock.index[day])

# Dual certificate. For item i and candidate j let p_i denote a certificate price
# and c_j the cell volume. The charge saved by selecting j cannot exceed
# sum_i units_i * max(p_i - c_j, 0) over items j can hold. Hence sum_i units_i*p_i
# minus the savings of selected candidates lower-bounds ANY feasible layout,
# even before rounding to whole trays. Every price vector gives a valid bound.
price = pd.read_csv(HERE / "bound_certificate.csv").set_index("sku_id").loc[sku.index, "bound_price_l"].to_numpy()
total_price = witness_units @ price
savings = (np.maximum(price[:, None] - cell_litres, 0) * fits).T @ witness_units
rank = np.argsort(-savings)
assert total_price - savings[rank[:4]].sum() > upper + TOL  # Covers one to four types.
lower_bound = total_price - savings[rank[:5]].sum()
others_four = savings[rank[:4]].sum()
eligible = np.flatnonzero(total_price - savings - others_four <= upper + TOL)
best = upper
competitive = 0
for combination in combinations(eligible, 5):
    js = list(combination)
    if total_price - savings[js].sum() > upper + TOL:
        continue
    required = np.where(fits[:, js], cell_litres[js], np.inf).min(axis=1)
    if not np.isfinite(required).all() or witness_units @ required > upper + TOL:
        continue
    competitive += 1
    best = min(best, size_racks(js)[0])
assert abs(upper - best) <= TOL

print(f"Candidates: {len(keys)}; competitive families checked exactly: {competitive}")
print("Witness days:", dict(zip(ZONES, witness_days)))
print(f"Physical design: {upper/1000:.4f} m3; rounding-free bound: {lower_bound/1000:.4f} m3")
print(f"Average occupied: {avg_volume/1000:.4f} m3; three-type common-height baseline: {baseline/1000:.4f} m3")
print("SKU counts:", np.bincount(assigned))
print(pd.DataFrame(peak_trays, index=ZONES, columns=list("ABCDE")).to_string())

