"""Optional real-CMO3 read-only test. Use completed references as argv.

python tests/probe_learning.py path/to/refA.cmo3 path/to/refB.cmo3
"""
import hashlib
import json
import statistics
import sys
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'src'))
import learning
import profiles
from projectio import Project


def file_hash(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').digest()


def main(args):
    paths = [Path(p).resolve(strict=True) for p in args]
    if not paths:
        raise SystemExit('Supply one or more finished .cmo3 reference files.')
    before = [file_hash(path) for path in paths]
    baseline = profiles.from_job({'rows':3,'limit':110000})
    result = learning.learn({'sources':list(map(str,paths)), 'profile':baseline,
                             'name':'Roundtrip'},None,lambda *args:None)
    portable = json.dumps(result['profile'], ensure_ascii=False, allow_nan=False)
    assert not any(path.name in portable for path in paths)
    fitted = profiles.normalize(json.loads(portable))
    assert fitted['params'] == baseline['params']
    print(result['summary'],flush=True)

    # All stratum probes (including backups) are excluded. Use remaining
    # layers to evaluate a geometric trend without reusing fitted examples.
    errors = []
    for path in paths:
        project = Project(path)
        buckets = learning._candidates(project)[0]
        reserved = {item['id'] for row in learning._strata(buckets) for item in row}
        for bucket in buckets.values():
            available = sorted((row for row in bucket if row[2]['id'] not in reserved),
                               key=lambda row: row[:2])
            for i in range(min(4,len(available))):
                idx = int((i+.5)*len(available)/min(4,len(available)))
                item = available[idx][2]
                try:
                    a = learning._compare(project,item,baseline)[1]
                    b = learning._compare(project,item,fitted)[1]
                except (ValueError,RuntimeError,ArithmeticError):
                    continue
                errors.append((abs(a[0]),abs(b[0]),abs(a[1]),abs(b[1])))
        del project

    print('Evaluable held-out layers:',len(errors))
    if errors:
        print('Median |log ratio|, boundary pitch before/after, point count before/after:',
              [round(statistics.median(col),4) for col in zip(*errors)])
    assert before == [file_hash(path) for path in paths]


if __name__ == '__main__':
    main(sys.argv[1:])
