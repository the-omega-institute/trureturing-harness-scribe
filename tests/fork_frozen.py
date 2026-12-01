"""Exercise the Rust fork verdict that consumes the canonical managed observations."""
import copy
import json
import subprocess
import sys


def run(executable, data, expected):
    result = subprocess.run([executable, 'compare-frozen-bindings'],
                            input=json.dumps(data), text=True, capture_output=True)
    assert result.returncode == expected, (result.returncode, result.stderr)
    if expected:
        assert 'frozen compiled statement mismatch: D5/Fork.lean' in result.stderr


def main():
    identity = {'name': 'n', 'kind': 'theorem', 'official_type': 'type'}
    observation = {'path': 'D5/Fork.lean', 'stored_statement': 'statement',
                   'compiled_statement': 'statement', 'stored': [identity],
                   'compiled': [dict(identity)]}
    executable = sys.argv[1]
    run(executable, [], 0)
    run(executable, [observation], 0)
    no_pair = copy.deepcopy(observation)
    no_pair['stored'][0]['official_type'] = None
    run(executable, [no_pair], 0)
    for field in ('kind', 'name', 'official_type'):
        wrong = copy.deepcopy(observation)
        wrong['compiled'][0][field] = 'wrong'
        run(executable, [wrong], 2)
    run(executable, [dict(observation, compiled=[])], 2)
    run(executable, [dict(observation, compiled_statement='wrong')], 2)


if __name__ == '__main__':
    main()
