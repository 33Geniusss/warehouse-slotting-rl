"""Optimize dedicated tray/rack types for the Casework 2 FAST_R99 stock.

Run: python optimize_tray_design.py
Example: python optimize_tray_design.py --max-types 7 --output-dir families/07_types
Requires numpy, pandas, scipy and numba. All dimensions are in mm; volumes in L.
"""
import argparse
from itertools import product
from pathlib import Path

import numpy as np
import pandas as pd
from numba import njit
from scipy.optimize import minimize


DATA = Path(__file__).resolve().parent / "inputs"
ZONES = ("Ambient", "Chilled", "Frozen")
OUTER = (600, 400)
INNER = (580, 380)
DIVIDER, CLEARANCE, STRUCTURE = 4, 10, 30
HEIGHT_STEP = 10
TOL = 1e-5


def candidates(sku):
    sides = np.rint(sku[["unit_width_cm", "unit_depth_cm"]].to_numpy() * 10).astype(int)
    footprint = np.sort(sides, axis=1) + CLEARANCE
    item_heights = np.rint(sku.unit_height_cm.to_numpy() * 10).astype(int) + CLEARANCE
    max_height = int(np.ceil(item_heights.max() / HEIGHT_STEP)) * HEIGHT_STEP
    designs, masks = [], []
    steps = [range(1, side // footprint.min() + 1) for side in INNER]
    for cols, rows in product(*steps):
        x = (INNER[0] - DIVIDER * (cols - 1)) // cols
        y = (INNER[1] - DIVIDER * (rows - 1)) // rows
        fits_xy = (footprint <= sorted((x, y))).all(axis=1)
        for height in range(HEIGHT_STEP, max_height + 1, HEIGHT_STEP):
            fits = fits_xy & (item_heights <= height)
            if fits.any():
                designs.append((cols, rows, x, y, height, height + STRUCTURE))
                masks.append(fits)
    return np.array(designs), np.array(masks)


def initial_family(cost, fits, mean_stock, max_types):
    # Use dominance only for this relaxed search. The exact search uses every design.
    kept = []
    for j in np.argsort(cost, kind="stable"):
        if not any(np.all(~fits[j] | fits[k]) for k in kept):
            kept.append(j)
    patterns, group = np.unique(fits[kept].T, axis=0, return_inverse=True)
    weight = np.bincount(group, weights=mean_stock)
    unit_cost = np.where(patterns, cost[kept], np.inf)
    universal = np.flatnonzero(patterns.all(axis=0))[0]
    if max_types == 1:
        return np.array(kept), patterns, group, np.array([universal])
    rng = np.random.default_rng(10380)
    best_score = np.inf
    for _ in range(35):
        options = np.delete(np.arange(len(kept)), universal)
        selected = np.r_[rng.choice(options, max_types - 1, replace=False), universal]
        while True:
            current = weight @ unit_cost[:, selected].min(axis=1)
            improved = current
            replacement = None
            for position in range(max_types):
                other = unit_cost[:, np.delete(selected, position)].min(axis=1)
                combined = np.minimum(other[:, None], unit_cost)
                # Zero-stock SKU groups must still fit at least one selected tray.
                valid = np.isfinite(combined).all(axis=0)
                scores = np.full(len(kept), np.inf)
                scores[valid] = np.einsum("i,ij->j", weight, combined[:, valid])
                j = scores.argmin()
                if scores[j] < improved - TOL:
                    improved = scores[j]
                    replacement = position, j
            if replacement is None:
                break
            selected[replacement[0]] = replacement[1]
        if current < best_score:
            best_score, best = current, selected.copy()
    return np.array(kept), patterns, group, best


@njit
def dual_loss(point, epsilon, delta, fits, cost, weights, scale, max_types):
    """Smoothed negative dual and its gradient; smoothing affects search speed only."""
    prices = point[:-1] / scale
    threshold = point[-1] * 100
    value = max_types * threshold - weights @ prices
    gradient = np.zeros(len(point))
    gradient[:-1] = -weights / scale
    gradient[-1] = max_types * 100
    for j in range(len(cost)):
        saving = 0.
        for i in range(len(prices)):
            if fits[j, i]:
                gap = prices[i] - cost[j]
                if gap >= epsilon:
                    saving += weights[i] * gap
                elif gap > -epsilon:
                    saving += weights[i] * (gap + epsilon)**2 / (4 * epsilon)
        gap = saving - threshold
        if gap <= -delta:
            continue
        if gap >= delta:
            multiplier = 1.
            value += gap
        else:
            multiplier = (gap + delta) / (2 * delta)
            value += (gap + delta)**2 / (4 * delta)
        gradient[-1] -= 100 * multiplier
        for i in range(len(prices)):
            if fits[j, i]:
                slope = min(1., max(0., (prices[i] - cost[j] + epsilon) / (2 * epsilon)))
                gradient[i] += weights[i] / scale[i] * multiplier * slope
    return value, gradient


def find_prices(patterns, cost, weights, selected):
    scale = np.sqrt(np.maximum(1, weights))
    prices = np.where(patterns[:, selected], cost[selected], np.inf).min(axis=1)
    point = np.r_[prices * scale, 100.]
    fits = patterns.T.copy()
    bounds = [(0., 170 * s) for s in scale] + [(0., 1500.)]
    best_bound = -np.inf
    for epsilon, delta in [(1., 1600.), (.35, 400.), (.12, 100.), (.05, 30.)]:
        result = minimize(dual_loss, point, args=(epsilon, delta, fits, cost, weights, scale, len(selected)),
                          jac=True, method="L-BFGS-B", bounds=bounds,
                          options={"maxiter": 400, "ftol": 1e-13, "maxcor": 15})
        point = result.x
        prices = point[:-1] / scale
        savings = (np.maximum(prices - cost[:, None], 0) * fits) @ weights
        bound = weights @ prices - np.sort(savings)[-len(selected):].sum()
        if bound > best_bound:
            best_bound, best_prices = bound, prices.copy()
    return best_prices


def competitive_families(ids, gains, count, target):
    """Each SKU can use only one tray type. Count its best saving only once."""
    if len(ids) < count:
        return
    savings = gains.sum(axis=1)
    rank = np.argsort(-savings)
    ordered = savings[rank]
    prefix = np.r_[0., np.cumsum(ordered)]
    if prefix[count] < target - TOL:
        return
    # An individual candidate must reach the target even when combined with
    # the largest count-1 savings, summed optimistically before removing overlap.
    end = np.count_nonzero(ordered + prefix[count - 1] >= target - TOL)
    for i in range(end - count + 1):
        if prefix[i + count] - prefix[i] < target - TOL:
            break
        j = rank[i]
        if count == 1:
            yield [ids[j]]
        else:
            tail = rank[i + 1:end]
            # Remove the gain already realized for each SKU by this choice.
            residual = np.maximum(gains[tail] - gains[j], 0.)
            for rest in competitive_families(ids[tail], residual, count - 1, target - savings[j]):
                yield [ids[j], *rest]


def solve(output_dir, max_types=5):
    sku = pd.read_csv(DATA / "QF_Facility_SKU_Master.csv").set_index("sku_id")
    history = pd.read_csv(DATA / "FAST_R99.csv")
    stock = history.pivot(index="effective_day", columns="sku_id", values="target_stock_units")
    daily = stock.loc[:, sku.index].to_numpy(dtype=np.int64)
    zones = sku.temperature_zone.to_numpy()
    designs, fits = candidates(sku)
    cells = designs[:, 0] * designs[:, 1]
    layer_volume = np.prod(OUTER) * designs[:, 5] / 1e6
    cost = layer_volume / cells

    def size(selection):
        ordered = sorted(selection, key=lambda j: (cost[j], tuple(designs[j])))
        unit_cost = np.where(fits[ordered].T, cost[ordered], np.inf)
        assigned = unit_cost.argmin(axis=1)
        peaks = np.zeros((len(ZONES), len(ordered)), dtype=int)
        for z, label in enumerate(ZONES):
            for t, j in enumerate(ordered):
                units = daily[:, (zones == label) & (assigned == t)].sum(axis=1)
                peaks[z, t] = ((units + cells[j] - 1) // cells[j]).max()
        return (peaks * layer_volume[ordered]).sum(), ordered, assigned, peaks

    kept, patterns, group, initial = initial_family(cost, fits, daily.mean(axis=0), max_types)
    best, selected, assigned, peaks = size(kept[initial])
    weights = np.zeros(len(sku))
    unit_volume = cost[np.array(selected)[assigned]]
    for label in ZONES:
        mask = zones == label
        day = (daily[:, mask] @ unit_volume[mask]).argmax()
        weights[mask] = daily[day, mask]
    prices = find_prices(patterns, cost[kept], np.bincount(group, weights=weights), initial)[group]

    # Every zone must accommodate at least its chosen witness day. For a family S,
    # price_total - sum(savings[S]) bounds its volume from below, even if partial
    # trays were possible. Discard a family only when a lower bound exceeds best.
    price_total = weights @ prices
    savings = (np.maximum(prices - cost[:, None], 0) * fits) @ weights
    rank = np.argsort(-savings)
    largest = savings[rank]
    print(f"Checking the full set of {len(designs)} candidate grids and heights.", flush=True)
    for count in range(1, max_types + 1):
        if price_total - largest[:count].sum() > best + TOL:
            continue
        eligible = rank[price_total - largest - largest[:count-1].sum() <= best + TOL]
        print(f"Checking {count}-type families among {len(eligible)} eligible candidates.", flush=True)
        gains = np.maximum(prices - cost[eligible, None], 0.) * fits[eligible] * weights
        for js in competitive_families(eligible, gains, count, price_total - best):
            minimum = np.where(fits[js].T, cost[js], np.inf).min(axis=1)
            if not np.isfinite(minimum).all() or weights @ minimum > best + TOL:
                continue
            volume, ordered, mapping, counts = size(js)
            if volume < best - TOL:
                best, selected, assigned, peaks = volume, ordered, mapping, counts

    names = np.array(list("ABCDEFGHIJKLMNOPQRSTUVWXYZ")[:len(selected)])
    result = pd.DataFrame(designs[selected], columns=["columns", "rows", "cell_x_clear_mm",
                          "cell_y_clear_mm", "clear_height_mm", "rack_pitch_mm"])
    result.insert(0, "tray_type", names)
    result.insert(3, "cells_per_tray", cells[selected])
    result["sku_count"] = np.bincount(assigned, minlength=len(selected))
    for z, label in enumerate(ZONES):
        result[label.lower() + "_peak_trays"] = peaks[z]
    print(result.to_string(index=False))
    print(f"Minimum installed tray-position volume: {best / 1000:.4f} m3")
    if output_dir is not None:
        output_dir.mkdir(parents=True, exist_ok=True)
        result.to_csv(output_dir / "tray_types.csv", index=False)
        mapping = sku[["temperature_zone", "unit_width_cm", "unit_depth_cm",
                       "unit_height_cm", "unit_weight_kg"]].copy()
        mapping["tray_type"] = names[assigned]
        for axis, i in [("x", 2), ("y", 3), ("height", 4)]:
            mapping[f"cell_clear_{axis}_mm"] = designs[np.array(selected)[assigned], i]
        mapping.to_csv(output_dir / "sku_tray_assignment.csv")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--max-types", type=int, choices=range(1, 11), default=5)
    parser.add_argument("--output-dir", type=Path, help="also write tray and SKU mapping CSVs")
    args = parser.parse_args()
    solve(args.output_dir, args.max_types)
