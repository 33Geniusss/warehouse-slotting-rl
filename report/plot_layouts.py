"""Plot the archived winning cabinet positions; coordinates match the 15-aisle simulator."""
from pathlib import Path
import matplotlib.pyplot as plt
from matplotlib.collections import PatchCollection
from matplotlib.patches import Rectangle,Patch
import pandas as pd

here=Path(__file__).resolve().parent
colors={"Ambient":"#86b599","Chilled":"#66a7c7","Frozen":"#8d85b3"}
fig,axes=plt.subplots(1,3,figsize=(10,3.95))
for stage,ax in zip("ABC",axes):
    racks=pd.read_csv(here.parent/"03_layout_results"/stage/"winner/geometry/racks.csv")
    for zone,group in racks.groupby("zone"):
        boxes=[Rectangle((1.904+(r.column-1)*2.008-1.004,r.aisle*4.42+r.side*1.555-.655),2.008,1.31) for r in group.itertuples()]
        ax.add_collection(PatchCollection(boxes,facecolor=colors[zone],edgecolor="none"))
    ax.scatter(-1,3*4.42,marker=">",s=38,color="#a33126")
    ax.set(xlim=(-3,66),ylim=(64,-3),aspect="equal",title="Layout "+stage)
    ax.axis("off")
fig.legend(handles=[Patch(color=c,label=z) for z,c in colors.items()]+[plt.Line2D([],[],color="#a33126",ls="",marker=">",label="Handoff")],
           loc="lower center",ncol=4,frameon=False)
fig.subplots_adjust(left=.02,right=.98,bottom=.13,top=.89,wspace=.12)
fig.savefig(here/"layout_comparison.png",dpi=190,bbox_inches="tight")
