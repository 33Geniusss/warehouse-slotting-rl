"""Size dedicated SKU cells and select a compact, nearly square aisle layout."""
import numpy as np
import pandas as pd

from pathlib import Path

HERE = Path(__file__).resolve().parent

OUT = HERE / "dedicated_capacity"
ZONES = ("Ambient", "Chilled", "Frozen")
CABINET_HEIGHT_MM = 2130
CABINET_WIDTH_M, CABINET_DEPTH_M, ROAD_M = 2.008, 1.310, 1.800


def compact_square_aisles(totals):
    # Compare the shortest feasible footprint at each aisle count. Beyond the
    # crossing, adding aisles increases depth and cannot increase minimum width.
    best = None
    for count in range(3, sum(totals) + 1):
        candidates = []
        for ambient in range(1, count - 1):
            for chilled in range(1, count - ambient):
                allocation = (ambient, chilled, count - ambient - chilled)
                if any(n > racks for n, racks in zip(allocation, totals)):
                    continue
                columns = max((racks + 2*n - 1) // (2*n) for racks, n in zip(totals, allocation))
                candidates.append((columns, allocation))
        if not candidates:
            continue
        columns, allocation = min(candidates)
        width = columns * CABINET_WIDTH_M + 2 * ROAD_M
        depth = count * (2 * CABINET_DEPTH_M + ROAD_M)
        score = (round(abs(width - depth), 6), width * depth, allocation)
        if best is None or score < best:
            best = score
        if depth >= width:
            break
    return dict(zip(ZONES, best[2]))


def main():
    with np.load(HERE.parent / "04_simulation/replenishment/casework_supply.npz") as trace:
        ids=trace["sku_ids"]
        opening=trace["opening"]

    design = HERE / "selected_five"
    sku = pd.read_csv(design / "sku_tray_assignment.csv").set_index("sku_id").loc[ids]
    sku = sku[["temperature_zone", "tray_type"]].copy()
    sku["dedicated_cells"] = opening.max(axis=0)
    assert (sku.dedicated_cells > 0).all()
    assert (opening <= sku.dedicated_cells.to_numpy()).all()
    specs = pd.read_csv(design / "tray_types.csv").set_index("tray_type")
    groups = []
    cabinet_types_by_zone = {zone: [] for zone in ZONES}
    for zone in ZONES:
        zone_skus = sku[sku.temperature_zone == zone]
        for name, items in zone_skus.groupby("tray_type"):
            cells = int(items.dedicated_cells.sum())
            spec = specs.loc[name]
            levels = CABINET_HEIGHT_MM // int(spec.rack_pitch_mm)
            capacity = levels * int(spec.cells_per_tray)
            cabinets = (cells + capacity - 1) // capacity
            groups.append((zone, name, cells, capacity, cabinets, cabinets * capacity))
            cabinet_types_by_zone[zone].extend([name] * cabinets)
    aisles = compact_square_aisles(tuple(len(cabinet_types_by_zone[z]) for z in ZONES))
    locations = []
    aisle_start = 1
    for zone, num_aisles in aisles.items():
        # Fill one column across both sides of all aisles before extending the rows.
        for i, name in enumerate(cabinet_types_by_zone[zone]):
            row = i % (2 * num_aisles)
            locations.append((len(locations) + 1, zone, name, aisle_start + row // 2,
                              "N" if row % 2 == 0 else "S", 1 + i // (2 * num_aisles)))
        aisle_start += num_aisles
    capacity = pd.DataFrame(groups, columns=["zone", "type", "dedicated_cells", "cells_per_cabinet",
                                             "cabinets", "installed_cells"])
    racks = pd.DataFrame(locations, columns=["cabinet", "zone", "type", "aisle", "side", "column"])
    assert capacity.dedicated_cells.sum() == sku.dedicated_cells.sum()
    assert (capacity.installed_cells >= capacity.dedicated_cells).all()
    assert (capacity.installed_cells - capacity.cells_per_cabinet < capacity.dedicated_cells).all()
    assert not racks.duplicated(["aisle", "side", "column"]).any()
    for _, side in racks.groupby(["aisle", "side"]):
        assert sorted(side.column) == list(range(1, len(side) + 1))
    width = racks.column.max() * CABINET_WIDTH_M + 2 * ROAD_M
    depth = sum(aisles.values()) * (2 * CABINET_DEPTH_M + ROAD_M)
    OUT.mkdir(exist_ok=True, parents=True)
    sku.to_csv(OUT / "sku_reservations.csv")
    capacity.to_csv(OUT / "capacity.csv", index=False)
    racks.to_csv(OUT / "rack_positions.csv", index=False)
    print(f"{len(racks)} cabinets; {width:.3f} m x {depth:.3f} m = {width * depth:.2f} m2")
    print(capacity.pivot(index="zone", columns="type", values="cabinets").fillna(0))


if __name__ == "__main__":
    main()
