"""Index one user-supplied SW assembly inspection. Never include customer CAD files in public builds."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("inspection", type=Path)
    parser.add_argument("assembly", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    data = json.loads(args.inspection.read_text(encoding="utf-8-sig"))
    source = args.assembly.resolve()
    items = [(source, data["source_sha256"])]
    catalog = []
    for part in data["parts"]:
        p = Path(part["file"]).resolve()
        if p.parent != source.parent or p.suffix.lower() != ".sldprt":
            raise ValueError(f"External part: {p}")
        items.append((p, part["source_sha256"]))
        dimensions = {}
        for d in part["dimensions"]:
            if d["dimension_type"] == 0 and 0.00001 <= d["value_si"] <= 2:
                key = d["name"].rsplit("@", 1)[0]
                dimensions[key] = round(d["value_si"] * 1000, 7)
        history = []
        sequence = []
        started = False
        for f in part["features"]:
            if started:
                sequence.append([f["depth"], f["type"], f["name"]])
                if f["depth"] == 0:
                    history.append(f["name"])
            if f["type"] == "OriginProfileFeature":
                started = True
        catalog.append(dict(file=p.name, bodies=part["body_count"], features=history, sequence=sequence, dimensions=dimensions,
                            instances=sum(Path(c["file"]).name == p.name for c in data["components"])))
    parts = {x["file"] for x in catalog}
    if parts != {Path(c["file"]).name for c in data["components"]} or len(parts) != 45 or data["component_count"] != 123:
        raise ValueError("Expected the complete 45-part / 123-component reference set")
    for file, digest in items:
        if hashlib.sha256(file.read_bytes()).hexdigest() != digest:
            raise ValueError(f"File has changed since inspection: {file}")
    dest = args.destination
    dest.mkdir(parents=True, exist_ok=False)
    for file, _ in items:
        shutil.copyfile(file, dest / file.name)
    index = dict(assembly=source.name, components=data["component_count"], parts=catalog)
    (dest / "tree.json").write_text(json.dumps(index, ensure_ascii=False, indent=2), encoding="utf-8")
    print(len(catalog), "parts,", sum(len(x["features"]) for x in catalog), "features and sketches,",
          sum(len(x["dimensions"]) for x in catalog), "length dimensions")


if __name__ == "__main__":
    main()
