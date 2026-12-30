"""Solve a ClaudeRevit simply supported beam request. SI calculation in N and mm."""
import json
import math
import sys
from pathlib import Path

import openseespy.opensees as ops


def solve(case):
    length, load, modulus, inertia, section = (case[k] for k in
        ("SpanMm", "LoadKnM", "E_MPa", "I_mm4", "W_mm3"))
    if not all(type(n) in (float, int) and math.isfinite(n) and n > 0
               for n in [length, load, modulus, inertia, section]):
        raise ValueError("Invalid beam properties")
    ops.wipe()
    ops.model("basic", "-ndm", 2, "-ndf", 3)
    # Two Euler-Bernoulli elements. Midspan is a node. Axial stiffness
    # decouples under transverse load in this linear pin/roller scheme.
    for tag in (1, 2, 3):
        ops.node(tag, (tag-1)*length/2, 0)
    ops.fix(1, 1, 1, 0)
    ops.fix(3, 0, 1, 0)
    ops.geomTransf("Linear", 1)
    for tag in (1, 2):
        ops.element("elasticBeamColumn", tag, tag, tag+1, 1.0, modulus, inertia, 1)
    ops.timeSeries("Linear", 1)
    ops.pattern("Plain", 1, 1)
    ops.eleLoad("-ele", 1, 2, "-type", "-beamUniform", -load)
    ops.system("BandGeneral")
    ops.numberer("Plain")
    ops.constraints("Plain")
    ops.integrator("LoadControl", 1)
    ops.algorithm("Linear")
    ops.analysis("Static")
    if ops.analyze(1):
        raise ArithmeticError("Analysis failed")
    ops.reactions()
    reaction = ops.nodeReaction(1, 2)
    if not math.isclose(reaction + ops.nodeReaction(3, 2), load*length, rel_tol=1e-7):
        raise ArithmeticError("Vertical force imbalance")
    moment = abs(ops.eleForce(1)[5])
    return dict(MomentKnM=moment/1e6, SupportKn=reaction/1000,
                DeflectionMm=-ops.nodeDisp(2, 2), StressMPa=moment/section)


if __name__ == "__main__":
    request = Path(sys.argv[1])
    if request.stat().st_size > 32768:
        raise ValueError("Oversized request")
    data = json.loads(request.read_text(encoding="utf-8-sig"))
    answer = dict(Solver="OpenSeesPy", Input=data, Result=solve(data))
    target = request.with_suffix(".result.json")
    with target.open("x", encoding="utf-8") as output:
        json.dump(answer, output, allow_nan=False)
    print(target)
