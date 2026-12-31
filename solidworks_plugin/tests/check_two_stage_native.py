"""Independent saved-assembly gate for the schema-v5 mating workflow."""
import json
import math
from collections import Counter
from pathlib import Path
import sys


folder = Path(sys.argv[1]).resolve()
parameters = json.loads((folder / "parameters.json").read_text(encoding="utf-8-sig"))
manifest = json.loads((folder / "parts_manifest.json").read_text(encoding="utf-8-sig"))
audit = json.loads((folder / "native_audit.json").read_text(encoding="utf-8-sig"))
assert parameters["schema_version"] == 5
assert manifest["schema_version"] == 5
assert audit["passed"] and not audit["issues"], audit["issues"]
hardware = parameters["two_stage"].get("hardware_version", 0) == 2
files = Counter(i["file"] for i in manifest["instances"])
detailed = any(files[f] for f in ("two_vent.SLDPRT", "二级通气器.SLDPRT"))
assert manifest["casting_revision"] == 3
assert detailed == hardware
if detailed:
    assert sum(v for k,v in files.items() if k.endswith(("_collar.SLDPRT","轴环.SLDPRT"))) == 6
    assert sum(v for k,v in files.items() if k.endswith(("_shim.SLDPRT","调整垫片.SLDPRT"))) == 6
    assert sum(v for k,v in files.items() if k.endswith(("_end_gasket.SLDPRT","端垫片.SLDPRT"))) == 6
    assert files["two_dipstick.SLDPRT"] + files["二级油标.SLDPRT"] == 1
    def casting_features(*names):
        part, = (p for p in audit["parts"] if Path(p["file"]).stem in names)
        return [f["name"] for f in part["features"] if f["type"] != "ProfileFeature"]

    base = casting_features("housing", "下箱体")
    lid = casting_features("cover", "二级箱盖")
    assert sum(f.endswith(("纵向肋板", "_Vertical_Rib")) for f in base) == 6
    assert sum(f.endswith(("斜面肋板", "_Sloped_Rib")) for f in lid) == 6
    for cn, en in [("左", "Left"), ("右", "Right")]:
        assert cn+"起吊耳" in lid or en+"_Lifting_Eye" in lid
        assert cn+"起吊耳孔" in lid or en+"_Lifting_Eye_Hole" in lid
    # The reopened transforms are checked against this plan by NativeAudit.
    housing = parameters["two_stage"]["housing"]
    roof = housing["axis_height"] + housing["upper_height"]
    for stems, delta in [(("two_inspection_gasket", "二级检查垫片"), 0),
                         (("two_inspection_plate", "二级检查板"), 1),
                         (("two_vent", "二级通气器"), -6.4)]:
        item, = (i for i in manifest["instances"] if Path(i["file"]).stem in stems)
        assert abs(item["z"] - roof - delta) < 1e-6, item
    dip, = (i for i in manifest["instances"] if Path(i["file"]).stem in ("two_dipstick", "二级油标"))
    assert all(abs(a-b)<1e-7 for a,b in zip(dip["placement"][:3], (math.sqrt(.5),0,-math.sqrt(.5))))
    assert abs(dip["x"]+18*math.sqrt(.5)-housing["x_min"]+13)<1e-6
    assert abs(dip["z"]-18*math.sqrt(.5)-housing["axis_height"]+32)<1e-6
    # Independent volume check catches a missing hole, wrong corner arc or an uncut gasket.
    area = 117*91 - (4-math.pi)*3.25**2 - 4*math.pi*2.75**2
    for stems, volume in [(("two_inspection_plate","二级检查板"), (area-math.pi*5.1**2)*2.6),
                          (("two_inspection_gasket","二级检查垫片"), area-84*60+(4-math.pi)*6**2)]:
        part, = (p for p in audit["parts"] if Path(p["file"]).stem in stems)
        assert abs(part["volume_mm3_high_accuracy"]-volume)<.05, (part["file"],volume,part["volume_mm3_high_accuracy"])
expected_components = 123 if detailed else 25
expected_parts = 47 if detailed else 22
assert len(manifest["instances"]) == manifest["component_count"] == expected_components
assert audit["assembly"]["top_level_count"] == expected_components
assert len(audit["parts"]) == expected_parts

mates = manifest["top_level_mates"]
if manifest.get("assembly_mates_added") is False:
    assert not mates and not audit["assembly"]["gear_mates"]
    assert len(audit["assembly"]["components"]) == expected_components
    assert all(part["is_fixed"] and part["mate_count"] == 0 for part in audit["assembly"]["components"])
    assert not any(f["type"].startswith("Mate") and f["type"] != "MateGroup" for f in audit["assembly"]["features"])
    print(f"Two-stage saved layout: {expected_parts} parts, {expected_components} fixed components, zero mates: PASS")
    sys.exit(0)
kinds = Counter(mate["kind"] for mate in mates)
if hardware:
    assert len(mates) in {265, 266} and kinds["gear"] == 2, kinds
else:
    assert kinds == {"concentric": 18, "distance": 19, "coincident": 20, "gear": 2}, kinds
features = {feature["name"]: feature for feature in audit["assembly"]["features"]}
assert len({mate["feature"] for mate in mates}) == len(mates)
assert all(mate["feature"] in features and features[mate["feature"]]["error"] == 0 for mate in mates)
assert {mate["feature"] for mate in mates if mate["kind"] == "gear"} == {
    "TS_high_stage_gear_ratio", "TS_low_stage_gear_ratio"}
gear_mates = {mate["name"]: mate for mate in audit["assembly"]["gear_mates"]}
assert set(gear_mates) == {"TS_high_stage_gear_ratio", "TS_low_stage_gear_ratio"}
aliases = {"输入轴": "input_shaft", "高速大齿轮": "high_wheel", "低速小齿轮": "low_pinion", "低速大齿轮": "low_wheel"}
def gear_id(filename):
    stem = Path(filename).stem
    return aliases.get(stem, stem)

for name, driver, driven in [
    ("TS_high_stage_gear_ratio", "input_shaft-1", "high_wheel-1"),
    ("TS_low_stage_gear_ratio", "low_pinion-1", "low_wheel-1"),
]:
    gear = gear_mates[name]
    assert gear_id(gear.get("driver_file") or gear["driver"].rsplit("-", 1)[0]) == driver.rsplit("-", 1)[0]
    assert gear_id(gear.get("driven_file") or gear["driven"].rsplit("-", 1)[0]) == driven.rsplit("-", 1)[0]
    assert gear["tooth_ratio_matches"] and gear["numerator"] > 0 and gear["denominator"] > 0
    assert features[name]["type"] == "MateGearDim"

components = audit["assembly"]["components"]
grounded = [part for part in components if part["is_fixed"]]
assert len(grounded) == 1 and grounded[0]["file"] in ("housing.SLDPRT","下箱体.SLDPRT"), grounded
assert all(part["mate_count"] >= 2 for part in components if part["file"] != grounded[0]["file"])
print(f"Two-stage saved assembly: {expected_parts} parts, {expected_components} components, "
      f"{len(mates)} native mates, one grounded housing: PASS")
