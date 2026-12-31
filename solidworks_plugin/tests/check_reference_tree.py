"""Check the isolated native output against the installed (private) CAD library."""
from pathlib import Path
import json
import sys

folder = Path(sys.argv[1]).resolve()
library = Path(__file__).resolve().parents[1] / "native_templates" / "two_stage"


def load(file):
    return json.loads(file.read_text(encoding="utf-8-sig"))


catalog = load(library / "tree.json")
report = load(folder / "native_tree_report.json")
assert not (folder / "incomplete.txt").exists()
assert (folder / report["assembly"]).is_file()
assert report["components"] == catalog["components"] == 123
original = {p["file"]: p for p in catalog["parts"]}
assert len(original) == len(report["parts"]) == 45
assert {p["source"] for p in report["parts"]} == set(original)
assert sum(p["instances"] for p in report["parts"]) == report["components"]
edited = {edit["file"] for edit in report["edits"]}
for item in report["parts"]:
    part = original[item["source"]]
    assert item["features"] == part["features"]
    assert item["verified_features"] == len(part["sequence"])
    assert item["instances"] == part["instances"]
    assert item["bodies"] == part["bodies"]
    assert item["file"] != item["source"]
    dest = folder / item["file"]
    assert dest.is_file()
    if item["source"] not in edited:
        assert dest.read_bytes() == (library / item["source"]).read_bytes(), item["file"]
if len(sys.argv) > 2:
    assert report["edits"] == load(Path(sys.argv[2]))
else:
    assert not edited
print("Reference feature trees: PASS,", sum(p["verified_features"] for p in report["parts"]),
      "features including children,", len(edited), "edited parts")
