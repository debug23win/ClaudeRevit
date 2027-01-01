"""Linear rigid-joint XZ frames. No external applications are launched."""
import csv
import hashlib
import json
import math
import sys
from pathlib import Path


def solve(case):
    import openseespy.opensees as ops
    ops.wipe()
    ops.model("basic", "-ndm", 2, "-ndf", 3)
    for n in case["nodes"]:
        ops.node(n["id"], n["x"], n["z"])
        ops.fix(n["id"], *n["fix"])
    ops.geomTransf("Linear", 1)
    for tag, m in enumerate(case["members"], 1):
        ops.element("elasticBeamColumn", tag, m["a"], m["b"],
                    m["area_mm2"], m["e_mpa"], m["i_mm4"], 1)
    ops.timeSeries("Linear", 1)
    ops.pattern("Plain", 1, 1)
    for n in case["nodes"]:
        ops.load(n["id"], *n["load"])
    ops.system("BandGeneral")
    ops.numberer("RCM")
    ops.constraints("Plain")
    ops.integrator("LoadControl", 1)
    ops.algorithm("Linear")
    ops.analysis("Static")
    if ops.analyze(1):
        raise ValueError("Unstable frame or failed solution")
    ops.reactions()
    nodes = [dict(id=n["id"], values=ops.nodeDisp(n["id"]) + ops.nodeReaction(n["id"]))
             for n in case["nodes"]]
    members = [dict(id=m["id"], forces=ops.eleForce(i))
               for i, m in enumerate(case["members"], 1)]
    return dict(solver="OpenSeesPy", nodes=nodes, members=members)


def exchange(path, mode="solve"):
    data = path.read_bytes()
    case = json.loads(data)
    digest = hashlib.sha256(data).hexdigest().upper()
    if mode == "csv":
        for kind in ("members", "nodes"):
            with path.with_suffix("."+kind+".csv").open("x", newline="", encoding="utf-8") as f:
                writer = csv.writer(f)
                fields = [k for k in case[kind][0] if k not in ("fix", "load")]
                writer.writerow(["sha256", *fields] + (["fixX","fixZ","fixR","Fx","Fz","M"] if kind=="nodes" else []))
                for item in case[kind]:
                    writer.writerow([digest, *(item[k] for k in fields), *item.get("fix", []), *item.get("load", [])])
        return
    if mode == "solve":
        output = solve(case)
    elif mode in ("LIRA", "SCAD", "Robot"):
        output = dict(solver=mode)
        for kind, key in (("nodes", "values"), ("members", "forces")):
            rows = output[kind] = []
            with path.with_suffix("."+kind+".result.csv").open(encoding="utf-8-sig") as f:
                for fingerprint, label, *values in csv.reader(f):
                    if fingerprint != digest or len(values)!=6:
                        raise ValueError("Wrong case or vector size")
                    rows.append({"id": int(label), key: list(map(float, values))})
    else:
        raise ValueError("Use solve, csv, LIRA, SCAD or Robot")
    for kind in ("members", "nodes"):
        if sorted(x["id"] for x in output[kind]) != sorted(x["id"] for x in case[kind]):
            raise ValueError("Incomplete or duplicate results")
    vectors = {n["id"]: n["values"] for n in output["nodes"]}
    residuals = [[], [], []]
    for n in case["nodes"]:
        fx, fz, moment = [a+b for a,b in zip(n["load"], vectors[n["id"]][3:])]
        residuals[0].extend((fx, abs(n["load"][0]), -abs(n["load"][0])))
        residuals[1].extend((fz, abs(n["load"][1]), -abs(n["load"][1])))
        residuals[2].extend((moment, n["x"]*fz, -n["z"]*fx))
    if any(abs(math.fsum(v)) > 1e-6*max(1,sum(map(abs,v))) for v in residuals):
        raise ValueError("Global reactions out of balance")
    output["sha256"] = digest
    text = json.dumps(output, allow_nan=False)
    with path.with_suffix(".result.json").open("x", encoding="utf-8") as f:
        f.write(text)


if __name__ == "__main__":
    exchange(Path(sys.argv[1]), *sys.argv[2:])
