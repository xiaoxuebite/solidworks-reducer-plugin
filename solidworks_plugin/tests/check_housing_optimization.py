"""Offline exact-tool equivalence and Python/C# recipe parity.

Run with a CadQuery-enabled Python; optionally pass --csharp-exe PATH to the
compiled HousingOptimizationSmoke.exe. No SolidWorks process is contacted.
"""
from __future__ import annotations

import argparse
from contextlib import contextmanager
from copy import deepcopy
import json
import math
import os
from pathlib import Path
import subprocess
import sys
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(ROOT), str(ROOT.parent / 'model_generator')]
from export_housing import (XY, _circle, _feature, _rectangle, _rectangle_bounds, _rectangle_union_curves,
                            optimize_housing_features, build_housing)
import shaft_params


@contextmanager
def reducer_environment(center):
    saved = {k: v for k, v in os.environ.items() if k.startswith('REDUCER_')}
    for key in saved:
        del os.environ[key]
    os.environ['REDUCER_CENTER_DISTANCE'] = str(center)
    try:
        yield
    finally:
        for key in list(os.environ):
            if key.startswith('REDUCER_'):
                del os.environ[key]
        os.environ.update(saved)


def generated(center, inner_width):
    params = SimpleNamespace(HIGH_BEARING=shaft_params.HIGH_BEARING,
                             LOW_BEARING=shaft_params.LOW_BEARING,
                             AXIAL_LAYOUT={'inner_width': inner_width, 'outer_width': inner_width + 56})
    with reducer_environment(center):
        return build_housing(params, optimize=False)


def contours(curves):
    """Split complete circles and sequential closed line/arc loops."""
    result, current = [], []
    for curve in curves:
        if curve['kind'] == 'circle':
            assert not current
            result.append([curve])
        else:
            if current:
                assert math.dist(current[-1]['end'], curve['start']) < 1e-8
            current.append(curve)
            if math.dist(current[0]['start'], curve['end']) < 1e-8:
                result.append(current)
                current = []
    assert not current, 'Open contour'
    return result


def tool(feature):
    import cadquery as cq
    origin, u, v = feature['origin'], feature['u'], feature['v']
    normal = (u[1]*v[2]-u[2]*v[1], u[2]*v[0]-u[0]*v[2], u[0]*v[1]-u[1]*v[0])
    plane = cq.Plane(origin=origin, xDir=u, normal=normal)

    def point(p):
        return cq.Vector(*(origin[i] + u[i]*p[0] + v[i]*p[1] for i in range(3)))

    wires = []
    for loop in contours(feature['curves']):
        if loop[0]['kind'] == 'circle':
            circle = loop[0]
            wire = cq.Wire.makeCircle(circle['radius'], point(circle['center']), normal)
        else:
            edges = [cq.Edge.makeLine(point(c['start']), point(c['end'])) if c['kind'] == 'line'
                     else cq.Edge.makeThreePointArc(point(c['start']), point(c['mid']), point(c['end']))
                     for c in loop]
            wire = cq.Wire.assembleEdges(edges)
        wires.append(wire)
    result = cq.Workplane(plane).newObject(wires).toPending().extrude(feature['depth'], combine=False).val()
    assert result.isValid(), feature['name']
    return result


def canonical(spec):
    """C# emits null optional properties; compare the complete meaningful recipe."""
    if isinstance(spec, dict):
        return {k: canonical(v) for k, v in spec.items() if v is not None and not (k == 'radius' and spec.get('kind') != 'circle')}
    if isinstance(spec, list):
        return [canonical(v) for v in spec]
    return spec


def guard_cases():
    def circle(name, x, depth=3):
        return _feature(name, 'cut', _circle(x, 0, 1), [0, 0, 0], XY, depth)
    for distance in (1.5, 2, 2.0000000005):
        assert len(optimize_housing_features([circle('Flange_Fastener_Hole_1', 0), circle('Flange_Fastener_Hole_2', distance)])) == 2
    assert len(optimize_housing_features([circle('Flange_Fastener_Hole_1', 0), circle('Flange_Fastener_Hole_2', 3)])) == 1
    assert len(optimize_housing_features([circle('Flange_Fastener_Hole_1', 0), circle('Flange_Fastener_Hole_2', 3, 4)])) == 2
    barrier = _feature('Barrier', 'boss', _circle(10, 0, 1), [0, 0, 0], XY, 3)
    assert len(optimize_housing_features([circle('Flange_Fastener_Hole_1', 0), barrier, circle('Flange_Fastener_Hole_2', 3)])) == 3
    try:
        optimize_housing_features([circle('Side_Oil_Groove_-1_Continuous', 0)])
        raise AssertionError('Earlier incompatible side groove accepted')
    except ValueError:
        pass
    # Side-groove rectangles are grouped only when the contours are disjoint.
    # Separately validate that exact unions with islands remain legal profiles.
    ring = [_feature('Side_Oil_Groove_-1_' + name, 'cut', _rectangle(x, y, w, h), [0, 0, 0], XY, 1)
            for name, x, y, w, h in [('Vertical', -2, 0, 2, 6), ('Top', 0, 2, 6, 2),
                                     ('Bottom', 0, -2, 6, 2), ('InnerTop', 2, 0, 2, 6)]]
    assert len(optimize_housing_features(ring)) == 2
    merged = dict(ring[0], name='Synthetic_Inner_Island',
                  curves=_rectangle_union_curves([_rectangle_bounds(f) for f in ring]))
    assert len(contours(merged['curves'])) == 2
    new_tool = tool(merged)
    assert math.isclose(new_tool.Volume(), 32, abs_tol=1e-9)
    pieces = [tool(f) for f in ring]
    old_tool = pieces[0].fuse(*pieces[1:])
    assert old_tool.cut(new_tool).Volume() == new_tool.cut(old_tool).Volume() == 0
    return {'lower': [barrier, circle('High_Bearing_Bore', -10), circle('Low_Bearing_Bore', 10), merged],
            'upper': [barrier, circle('High_Bearing_Bore', -10), circle('Low_Bearing_Bore', 10)],
            'cover_offset_z': 1, 'expected_lower_bounds': [-20, -20, -20, 20, 20, 20],
            'expected_upper_bounds': [-20, -20, -20, 20, 20, 20]}


def verify_case(label, original, output, csharp_exe):
    source = deepcopy(original)
    optimized = dict(original, **{part: optimize_housing_features(original[part]) for part in ('lower', 'upper')})
    assert original == source, 'Optimizer mutated the source'
    groups, max_difference = [], 0.0
    for part in ('lower', 'upper'):
        features, new = original[part], optimized[part]
        assert optimize_housing_features(new) == new
        if len(features) == (54 if part == 'lower' else 30):
            assert len(new) == (32 if part == 'lower' else 20)
        if part == 'lower' and any(f['name'].startswith('Side_Oil_Groove_') for f in features):
            assert {f['name'] for f in new if f['name'].startswith('Side_Oil_Groove_')} == {
                'Side_Oil_Groove_Active_Combined', 'Side_Oil_Groove_Bridge_Combined'}
        for name in ('High_Bearing_Bore', 'Low_Bearing_Bore'):
            assert [f for f in features if f['name'] == name] == [f for f in new if f['name'] == name]
        by_name = {f['name']: f for f in features}
        for feature in new:
            contours(feature['curves'])
            if not feature.get('source_features'):
                continue
            if any(name not in by_name for name in feature['source_features']):
                assert by_name[feature['name']] == feature, 'Already optimized feature changed'
                continue
            pieces = [tool(by_name[name]) for name in feature['source_features']]
            old_tool = pieces[0].fuse(*pieces[1:])
            new_tool = tool(feature)
            difference = [old_tool.cut(new_tool).Volume(), new_tool.cut(old_tool).Volume()]
            assert max(difference) < 1e-8, (label, part, feature['name'], difference)
            max_difference = max(max_difference, *difference)
            groups.append({'part': part, 'name': feature['name'], 'source_features': feature['source_features'],
                           'old_minus_new_mm3': difference[0], 'new_minus_old_mm3': difference[1]})
    if csharp_exe:
        source_path, result_path = output / (label + '_original.json'), output / (label + '_csharp.json')
        source_path.write_text(json.dumps({'housing': original}), encoding='utf-8')
        subprocess.run([str(csharp_exe), str(source_path), str(result_path)], check=True)
        assert canonical(json.loads(result_path.read_text(encoding='utf-8-sig'))) == canonical(optimized), label + ' C#/Python mismatch'
    report = {'case': label, 'original_counts': [len(original[p]) for p in ('lower', 'upper')],
              'optimized_counts': [len(optimized[p]) for p in ('lower', 'upper')],
              'groups': groups, 'max_symmetric_difference_mm3': max_difference}
    print(f"{label}: {report['original_counts']} -> {report['optimized_counts']}; {len(groups)} groups; max cut-tool difference {max_difference:g} mm^3")
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--csharp-exe', type=Path)
    parser.add_argument('--output', type=Path, default=ROOT / '.tmp/verification_native_safe')
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    cases = [('legacy_parameters_v4', json.loads((ROOT / 'parameters_v4.json').read_text(encoding='utf-8-sig'))['housing']),
             ('center59_width98', generated(59, 42)), ('center90_width98', generated(90, 42)),
             ('center59_width120', generated(59, 64)), ('center90_width140', generated(90, 84)),
             ('synthetic_inner_island', guard_cases())]
    reports = [verify_case(label, spec, args.output, args.csharp_exe) for label, spec in cases]
    report_path = args.output / 'cut_tool_equivalence.json'
    report_path.write_text(json.dumps(reports, indent=2), encoding='utf-8')
    print('Exact OCC cut-tool equivalence / safety fallbacks / idempotence: PASS')
    if args.csharp_exe:
        print('C#/Python optimized recipe parity: PASS')
    print(report_path)


if __name__ == '__main__':
    main()
