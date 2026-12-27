"""Exercise varied design inputs and the generated assembly's accessory settings."""
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(ROOT.parent), str(ROOT)]
from two_stage_design import calculate, handle_request


def main():
    destination = Path(sys.argv[1]).resolve()
    destination.mkdir(parents=True, exist_ok=True)
    build = ROOT / (ROOT / 'latest-build.txt').read_text().strip()
    launcher = build / 'ReducerLauncher.exe'
    designs = {
        'baseline': {},
        'changed_teeth': {'high_wheel_teeth': 112, 'low_wheel_teeth': 115},
        'helical': {'high_gear_type': 'helical', 'high_helix_angle': 15,
                    'low_gear_type': 'helical', 'low_helix_angle': -15},
        'wider_gears': {'high_pinion_width': 42, 'high_wheel_width': 39,
                        'low_pinion_width': 64, 'low_wheel_width': 59},
        'larger_modules': {'high_module': 1.5, 'low_module': 2.0},
        'reverse_helix': {'high_gear_type': 'helical', 'high_helix_angle': -12,
                          'low_gear_type': 'helical', 'low_helix_angle': 12},
    }
    models = {name: calculate(values) for name, values in designs.items()}
    models['auto_duty'] = handle_request({'action': 'two_auto', 'parameters': {
        'input_speed_rpm': 1350, 'input_power_kw': 1.2, 'target_output_speed_rpm': 100}})['design']
    passed = []
    for name, design in models.items():
        model = design['model_parameters']
        path = destination / f'{name}.json'
        path.write_text(json.dumps(model, ensure_ascii=False), encoding='utf-8')
        result = subprocess.run([str(launcher), '--validate', str(path)], capture_output=True)
        if design['system_checks_passed'] and not result.returncode:
            passed.append(name)
        print(name, design['system_checks_passed'], result.returncode, flush=True)
        if result.returncode:
            print(result.stderr.decode('utf-8',errors='replace'), flush=True)
    assert set(passed) == set(models)
    wide = calculate(dict(high_pinion_width=64, high_wheel_width=59,
                          low_pinion_width=113, low_wheel_width=108))
    assert wide['checks']['native_geometry']['passed']
    layout = wide['model_parameters']['two_stage']
    assert all(section['length'] > 0 for shaft in layout['shafts'] for section in shaft['sections'])
    assert layout['housing']['y_max'] == 295
    assert all(b['rear_y'] in (257, 258) for b in layout['bearings'])
    for thickness in (6, 12, 18, 24, 35):
        model = models['baseline']['model_parameters']
        model['two_stage']['end_cover_thickness'] = thickness
        path = destination / f'cover_{thickness}.json'
        path.write_text(json.dumps(model, ensure_ascii=False), encoding='utf-8')
        subprocess.run([str(launcher), '--validate', str(path)], check=True)
        print('cover', thickness, flush=True)


if __name__ == '__main__':
    main()
