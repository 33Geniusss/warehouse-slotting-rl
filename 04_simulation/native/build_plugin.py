"""Build the Windows traffic plug-in for the Unity editor and standalone player."""
import os
import subprocess
from pathlib import Path

here=Path(__file__).resolve().parent
engine=here.parents[1]/"02_optimization/simulation/cpp_engine"
sources=["traffic","bidirectional","replay","fleet","dispatch"]
target=here.parent/"unity_project/Assets/Plugins/x86_64/qf_traffic.dll"
subprocess.run([os.environ.get("CXX","g++"),"-std=c++17","-O2","-ffp-contract=off","-shared",
                "-static","-I",str(engine),*[str(engine/(n+".cpp")) for n in sources],
                str(here/"unity_traffic.cpp"),"-o",str(target)],check=True)
