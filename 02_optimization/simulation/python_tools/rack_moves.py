"""Propose eight zone-compatible moves from one incumbent cabinet arrangement."""

import numpy as np


def propose(racks, tasks, year, trip_seconds, seed):
    """Return (move family, rack IDs) in stable order. A triple is a cyclic move."""
    rows = racks.aisle.to_numpy()
    zones = racks.zone.to_numpy()
    kinds = racks.type.to_numpy()
    times = np.asarray(trip_seconds)
    tray_racks = year["rack"]
    task_racks = tray_racks[tasks["tray"]]
    # One task is one cabinet visit, including simultaneous two-unit releases.
    order_ids = year["order_id"]
    sorted_ids = np.argsort(order_ids)
    order_idx = sorted_ids[np.searchsorted(order_ids[sorted_ids], tasks["order"])]
    assert np.array_equal(order_ids[order_idx], tasks["order"])
    hour = np.clip(year["orders"]["release"][order_idx] // 18000, 0, 7)
    bins = hour + year["order_day"][order_idx] * 8
    profile = np.bincount(task_racks * 2920 + bins, minlength=len(rows)*2920).reshape(-1,2920)
    visits = profile.sum(axis=1)
    i, j = np.triu_indices(len(rows), 1)
    ok = (zones[i] == zones[j]) & (kinds[i] != kinds[j])
    i, j = i[ok], j[ok]
    proposals = []
    used = set()

    def select(label, values, count):
        before = len(proposals)
        for pos in np.argsort(-values, kind="stable"):
            if not np.isfinite(values[pos]):
                break
            pair = int(i[pos]), int(j[pos])
            if pair not in used:
                used.add(pair)
                proposals.append((label, pair))
            if len(proposals) == before + count:
                return
        raise ValueError("Insufficient distinct feasible moves")

    select("travel", (visits[i]-visits[j])*(times[i]-times[j]), 3)

    # Reduction in the sum of squared day-hour aisle loads after the swap.
    # Inner products avoid allocating a pairs-by-2920 temporary array.
    lane = np.zeros((rows.max()+1, profile.shape[1]), dtype=np.float64)
    np.add.at(lane, rows, profile)
    fp = profile.astype(np.float64)
    lp = lane @ fp.T
    pp = fp @ fp.T
    gain = 2*(lp[rows[i],i]-lp[rows[i],j]-lp[rows[j],i]+lp[rows[j],j]
              -pp[i,i]-pp[j,j]+2*pp[i,j])
    # Prefer nearby aisles and similar round trips for the congestion candidates.
    gain /= (1+abs(rows[i]-rows[j]))*(1+abs(times[i]-times[j])/10)
    gain[rows[i] == rows[j]] = -np.inf
    select("peak", gain, 2)

    # Travel lower bound after repacking each group in descending copy frequency.
    # Swapping a near and far cabinet shifts intervening ranks only within the
    # two affected groups; other groups keep their contribution to the bound.
    caps = year["caps"]
    capacity = np.bincount(tray_racks, weights=caps, minlength=len(rows)).astype(int)
    groups = year["tray_group"][np.unique(tray_racks, return_index=True)[1]]
    freq = np.bincount(year["copy"], minlength=len(year["source_sku"]))
    copy_group = year["sku_group"][year["source_sku"]]
    # Use precomputed group costs for all single cabinet relocations.
    relocation = np.zeros((len(rows),len(rows)))
    for group in np.unique(groups):
        ids = np.flatnonzero(groups == group)
        order = ids[np.argsort(times[ids], kind="stable")]
        per = capacity[order[0]]
        assert np.all(capacity[ids] == per)
        heat = np.zeros(len(ids)*per)
        f = np.sort(freq[copy_group == group])[::-1]
        heat[:len(f)] = f
        block = heat.reshape(-1,per).sum(axis=1)
        t = times[order]
        base = t @ block
        destinations = np.flatnonzero((zones == zones[ids[0]]) & (groups != group))
        for k, cabinet in enumerate(order):
            # Other cabinets retain time ordering. Insert moved cabinet at
            # the appropriate rank for each possible destination.
            remaining = np.delete(t,k)
            ranks = np.searchsorted(remaining,times[destinations])
            prefix = np.r_[0,np.cumsum(remaining*block[:-1])]
            suffix = np.r_[np.cumsum((remaining*block[1:])[::-1])[::-1],0]
            relocation[cabinet,destinations] = base-(prefix[ranks]+times[destinations]*block[ranks]+suffix[ranks])
    select("repack", relocation[i,j]+relocation[j,i], 2)

    rng = np.random.default_rng(seed)
    eligible = [z for z in np.unique(zones) if len(np.unique(kinds[zones==z])) >= 3]
    zone = rng.choice(eligible)
    types = rng.choice(np.unique(kinds[zones==zone]), size=3, replace=False)
    triple = tuple(int(rng.choice(np.flatnonzero((zones==zone)&(kinds==t)))) for t in types)
    proposals.append(("cycle",triple))
    return proposals


def relocate(racks, ids):
    result = racks.copy()
    columns = ["aisle","column","side","aisle_columns"]
    ids = list(ids)
    result.loc[ids,columns] = racks.loc[ids[1:]+ids[:1],columns].to_numpy()
    return result
