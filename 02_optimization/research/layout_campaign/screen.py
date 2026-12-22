"""Generate the two equal-area connectors for stage B."""
# All openings use absolute, one-based cabinet column and aisle indices.
def install(base, cuts):
    limit = int(base.column.max())
    blocked = {a:set() for a in base.aisle.unique()}
    for c,lo,hi in cuts:
        for a in range(lo-1,hi):
            blocked[a].add(c)
    out=base.copy()
    vacant={}; overflow=[]
    for (a,side),face in base.groupby(["aisle","side"]):
        ids=face.sort_values("column").index.to_numpy()
        slots=[c for c in range(1,limit+1) if c not in blocked[a]]
        k=min(len(ids),len(slots))
        out.loc[ids[:k],"column"]=slots[:k]
        vacant[a,side]=slots[k:]
        overflow.extend(ids[k:])
    for idx in overflow:
        r=base.loc[idx]
        possible=[(abs(a-r.aisle),side!=r.side,slots[0],a,side)
                  for (a,side),slots in vacant.items()
                  if slots and zones_by_row(base,a)==r.zone]
        if not possible:
            return None
        _,_,c,a,side=min(possible)
        out.loc[idx,["aisle","side","column"]]=[a,side,c]
        vacant[a,side].pop(0)
    out["aisle_columns"]=out.groupby("aisle").column.transform("max")
    assert len(out)==873 and not out.duplicated(["aisle","side","column"]).any()
    assert out.column.max()==limit and out.aisle.max()==base.aisle.max()
    assert out[["rack","zone","type"]].equals(base[["rack","zone","type"]])
    for a,face in out.groupby("aisle"):
        assert set(range(1,face.column.max()+1))-set(face.column)==blocked[a]
        assert face.zone.nunique()==1
    return out

def zones_by_row(base,a):
    return base.loc[base.aisle==a,"zone"].iat[0]

