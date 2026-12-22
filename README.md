# QF Automated Warehouse

This Georgia Tech ISYE 6202 team project explores how to assign 2,000 products to storage trays. We used [REINFORCE in PyTorch](02_optimization/simulation/python_tools/train_dedicated.py) to tune a slotting policy and evaluated each assignment in a C++ simulator.

Across 127,148 simulated orders, the best solution for layout C reduced daytime cost by **18.55%** relative to the best solution for layout A. Orders taking more than five minutes fell from **564 to 80**. These results reflect both the floor plan and product placement. See the [layout comparison](03_layout_results/stage_summary.csv) and [full report](Report.pdf).

## Project files

| File or folder | What it contains |
|---|---|
| [Report.pdf](Report.pdf) | Our final report. It explains our design and compares layouts A, B, and C. |
| [README.md](README.md) | This file guide and the steps to run the simulation. |
| [requirements.txt](requirements.txt) | Python packages for the analysis and training scripts. |
| [01_rack_design/](01_rack_design/) | Tray sizes and cabinet counts. [type_count_comparison.csv](01_rack_design/type_count_comparison.csv) compares designs with one to ten tray types. |
| [02_optimization/](02_optimization/) | Order data and code for choosing where to put products and cabinets. |
| [03_layout_results/](03_layout_results/) | The best cabinet and product positions for each layout. [stage_summary.csv](03_layout_results/stage_summary.csv) compares the results for A, B, and C. |
| [04_simulation/](04_simulation/) | The Windows players, Unity project, simulation code, and nightly refill times. |
| [report/](report/) | The figures and [LaTeX source](report/Report.tex) for the report. |

## Run the simulation

1. On 64-bit Windows, open [04_simulation/players/](04_simulation/players/). Choose folder `A`, `B`, or `C`. **C is our final layout.**
2. Double-click `QF Dedicated.exe`. Keep it in its folder with the other files. You can run it without installing Unity or Python.
3. Enter a day number from 0 to 364 or a date. Picking runs during the day. Refill starts at 18:00 on days 0 to 363. Day 364 shows picking only.
