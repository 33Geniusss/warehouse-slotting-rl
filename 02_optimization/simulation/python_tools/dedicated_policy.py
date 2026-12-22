"""Three-term deterministic constructor and CPU expansion of a year's FEFO orders."""
import numpy as np
import torch
from numba import njit
from dedicated_year import TASK


@njit(cache=True)
def place(sequence, orders_by_copy, copy_offsets, order_offsets, event_copy,
          sku, rack, cap, group, sku_group, times, bins, mass, volume, weights, scales):
    n=len(sequence)
    chosen=np.full(n,-1,np.int32)
    occupancy=np.zeros(len(cap),np.int32)
    load=np.zeros((int(rack.max())+1,8))
    helpers=np.zeros(len(cap))
    pending=np.full(len(cap),-1,np.int32)
    examples=np.zeros((n,3))
    pools=[np.flatnonzero(group==g) for g in range(int(group.max())+1)]
    pending_bonus=np.zeros(len(pools),np.bool_)
    first_free=np.zeros(len(pools),np.int64)
    max_basket=int(np.max(np.diff(order_offsets)))
    touched=np.empty(max_basket,np.int32)
    for c in sequence:
        s=sku[c]
        visits=copy_offsets[c+1]-copy_offsets[c]
        group_id=sku_group[s]
        pool=pools[group_id]
        start=first_free[group_id]
        while start<len(pool) and occupancy[pool[start]]>=cap[pool[start]]:
            start+=1
        if start==len(pool):
            raise ValueError("No compatible vacant cell")
        first_free[group_id]=start
        if visits==0 and not pending_bonus[group_id]:
            # All three features are zero; stable tie-breaking chooses the first free tray.
            best=pool[start]
            chosen[c]=best
            occupancy[best]+=1
            continue
        # Co-pick proxy: count distinct orders where adding this item would pair
        # with a currently unmatched item, respecting two-piece/load/volume limits.
        for pos in range(copy_offsets[c],copy_offsets[c+1]):
            order=orders_by_copy[pos]
            tcount=0
            for e in range(order_offsets[order],order_offsets[order+1]):
                other=event_copy[e]
                t=chosen[other]
                if t<0:
                    continue
                prev=pending[t]
                if prev==-1:
                    touched[tcount]=t
                    tcount+=1
                u=sku[other]
                if prev>=0 and mass[prev]+mass[u]<=19 and volume[prev]+volume[u]<=45:
                    pending[t]=-2
                else:
                    pending[t]=u
            for i in range(tcount):
                t=touched[i]
                u=pending[t]
                if u>=0 and mass[s]+mass[u]<=19 and volume[s]+volume[u]<=45:
                    helpers[t]+=1
                    pending_bonus[group[t]]=True
                pending[t]=-1
        best=-1
        lowest=np.inf
        previous_rack=-1
        busy=0.
        for index in range(start,len(pool)):
            t=pool[index]
            if occupancy[t]>=cap[t]:
                continue
            base=visits*times[t]
            if rack[t]!=previous_rack:
                previous_rack=rack[t]
                busy=0.
                for h in range(8):
                    busy+=bins[c,h]*load[previous_rack,h]/365.
            bonus=helpers[t]
            score=weights[0]*base/scales[0]-weights[1]*bonus/scales[1]+weights[2]*busy/scales[2]
            if score<lowest:
                lowest=score
                best=t
                examples[c,0]=base
                examples[c,1]=bonus
                examples[c,2]=busy
        if best<0:
            raise ValueError("No compatible vacant cell")
        chosen[c]=best
        occupancy[best]+=1
        for h in range(8):
            load[rack[best],h]+=bins[c,h]
        if pending_bonus[group_id]:
            for t in pool:
                helpers[t]=0.
            pending_bonus[group_id]=False
    return chosen,examples


class Policy:
    def __init__(self,data):
        self.data=data
        copy,owner,sku=data["copy"],data["owner"],data["source_sku"]
        bins=np.bincount(copy*8+data["timebin"],minlength=len(sku)*8).reshape(-1,8)
        heat=bins.sum(axis=1)
        self.args=(np.argsort(-heat,kind="stable"),owner[np.argsort(copy,kind="stable")],
                   np.r_[0,np.cumsum(heat)],np.r_[0,np.cumsum(np.bincount(owner,minlength=len(data["order_id"])))],
                   copy,sku,data["rack"],data["caps"],data["tray_group"],data["sku_group"],data["travel"],
                   bins,data["weight"],data["volume"])
        # Fixed calibration reference for all weights, including the equal-weight baseline.
        _,features=place(*self.args,np.ones(3),np.array([1000.,1.,10.]))
        self.scales=np.array([np.percentile(v[v>0],90) if (v>0).any() else 1. for v in features.T])
        self.sku=torch.as_tensor(sku,device="cpu")
        self.start=torch.as_tensor(np.r_[0,np.cumsum(data["quota"])[:-1]],device="cpu")
        self.cap=torch.as_tensor(data["caps"],device="cpu")
        self.event=torch.as_tensor(copy,device="cpu")
        self.owner=torch.as_tensor(owner,device="cpu")
        self.ids=torch.as_tensor(data["order_id"].astype(np.int64),device="cpu")
        self.m=torch.as_tensor(data["weight"],device="cpu")[self.sku[self.event]]
        self.v=torch.as_tensor(data["volume"],device="cpu")[self.sku[self.event]]
        self.idx=torch.arange(len(copy),device="cpu")

    def build(self,weights):
        tr,_=place(*self.args,weights,self.scales)
        # Assign fixed physical cells by SKU within tray. Mapping the FEFO rank to
        # sorted physical IDs reproduces actual receipt/pick ties for THIS layout.
        sku=self.data["source_sku"]
        order=np.lexsort((np.arange(len(tr)),sku,tr))
        counts=np.bincount(tr,minlength=len(self.data["caps"]))
        assert np.all(counts<=self.data["caps"])
        cell=np.arange(len(tr))-np.repeat(np.cumsum(counts)-counts,counts)
        packed=tr[order].astype(np.int64)*16+cell
        return packed[np.argsort(sku[order],kind="stable")].astype(np.int32)

    @torch.inference_mode()
    def tasks(self,mapping):
        code=torch.as_tensor(mapping,device="cpu")[self.event].long()
        tray=code//16
        key=self.owner*(len(self.cap)+1)+tray
        by_key=torch.argsort(key,stable=True)
        keys=key[by_key]
        changed=torch.ones_like(keys,dtype=torch.bool)
        changed[1:]=keys[1:]!=keys[:-1]
        first=by_key[torch.cummax(torch.where(changed,self.idx,0),0).values]
        ix=by_key[torch.argsort(first,stable=True)]
        k=key[ix]
        m,v=self.m[ix],self.v[ix]
        link=torch.zeros_like(changed)
        link[1:]=(k[1:]==k[:-1])&(m[1:]+m[:-1]<=19)&(v[1:]+v[:-1]<=45)
        chain=torch.cummax(torch.where(link,0,self.idx),0).values
        second=(self.idx-chain)%2==1
        a=self.idx[~second]
        b=torch.clamp(a+1,max=len(ix)-1)
        paired=(a!=b)&second[b]
        owner=self.owner[ix[a]]
        fields=torch.stack([self.ids[owner],tray[ix[a]],code[ix[a]]%16,
                            torch.where(paired,code[ix[b]]%16,-1)],dim=1).cpu().numpy()
        qty=torch.stack([m[a]+torch.where(paired,m[b],0),v[a]+torch.where(paired,v[b],0)],dim=1).cpu().numpy()
        out=np.empty(len(a),dtype=TASK)
        for j,name in enumerate(TASK.names[:4]):
            out[name]=fields[:,j]
        out["weight"]=np.round(qty[:,0],3)
        out["volume"]=np.round(qty[:,1],6)
        day=self.data["order_day"][owner.cpu().numpy()]
        assert len(a)+int(paired.sum())==len(self.idx)
        return out,np.r_[0,np.cumsum(np.bincount(day,minlength=365))]
