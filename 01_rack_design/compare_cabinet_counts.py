"""Evaluate each archived volume-designed family with the same dedicated stock quotas."""
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent

def main():
    stock = pd.read_csv(HERE / "dedicated_capacity/sku_reservations.csv").set_index("sku_id")
    groups = []
    summaries = []
    for folder in sorted((HERE / "families").glob("*_types")):
        types = pd.read_csv(folder / "tray_types.csv").set_index("tray_type")
        assignments = pd.read_csv(folder / "sku_tray_assignment.csv").set_index("sku_id")
        assert assignments.index.is_unique and set(assignments.index) == set(stock.index)
        assigned = assignments.loc[stock.index, ["temperature_zone", "tray_type"]].copy()
        assert assigned.temperature_zone.equals(stock.temperature_zone)
        assigned["cells"] = stock.dedicated_cells
        counts = assigned.groupby(["temperature_zone","tray_type"]).cells.sum().reset_index()
        counts = counts.join(types[["cells_per_tray","rack_pitch_mm"]], on="tray_type")
        counts["levels"] = 2130 // counts.rack_pitch_mm
        counts["cells_per_cabinet"] = counts.cells_per_tray * counts.levels
        counts["cabinets"] = (counts.cells + counts.cells_per_cabinet - 1) // counts.cells_per_cabinet
        counts["installed_cells"] = counts.cells_per_cabinet * counts.cabinets
        counts["cabinet_types"] = len(types)
        groups.append(counts)
        zones = counts.groupby("temperature_zone").cabinets.sum()
        summaries.append(dict(cabinet_types=len(types), dedicated_cabinets=int(zones.sum()),
                              ambient=zones.Ambient, chilled=zones.Chilled, frozen=zones.Frozen,
                              dedicated_cells=int(counts.cells.sum()), installed_cells=int(counts.installed_cells.sum())))
        if len(types) == 5:
            reference = pd.read_csv(HERE / "dedicated_capacity/capacity.csv").set_index(["zone","type"])
            counted = counts.set_index(["temperature_zone","tray_type"]).reindex(reference.index)
            np.testing.assert_array_equal(counted.cabinets,reference.cabinets)
            assert counts.cabinets.sum()==873 and counts.installed_cells.sum()==42420
    pd.concat(groups).to_csv(HERE / "cabinet_counts_by_zone_type.csv", index=False)
    table = pd.read_csv(HERE / "volume_by_type_count.csv").merge(pd.DataFrame(summaries),validate="one_to_one")
    table.to_csv(HERE / "type_count_comparison.csv", index=False)


if __name__=="__main__":
    main()
