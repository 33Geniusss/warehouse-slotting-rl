from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "data"
TASK = np.dtype([("order", "<i4"), ("tray", "<i4"), ("first", "<i4"),
                 ("second", "<i4"), ("weight", "<f8"), ("volume", "<f8")])


def write_days(path, array, ends):
    with path.open("wb") as f:
        np.array(len(ends)-1, "<i4").tofile(f)
        for lo, hi in zip(ends, ends[1:]):
            np.array(hi-lo, "<i4").tofile(f)
            array[lo:hi].tofile(f)
