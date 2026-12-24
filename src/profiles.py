"""Versioned JSON profile contract shared by the UI and geometry engine.

Camera, file selection and mask choices belong to the job, never to the
personal geometry profile. caseLibrary is an opaque tag, not an input path.
"""
import json
import math
import sys
from pathlib import Path


VERSION = 1
CATEGORIES = {
    'eyelash': 'Eyelashes',
    'normal': 'General', 'hair': 'Hair', 'jewel': 'Accessories', 'face': 'Face detail',
    'body': 'Body / clothing', 'skin': 'Flat skin', 'stroke': 'Thin lines', 'longHair': 'Long hair'
}
PROFILE_DIR = ((Path(sys.executable) if getattr(sys, 'frozen', False)
                else Path(__file__)).resolve().parent.parent / 'profiles')
try:
    DEFINITIONS = json.loads((PROFILE_DIR / 'parameters.json').read_text('utf-8-sig'))
except (OSError, ValueError) as exc:
    raise ValueError('Missing or invalid  profiles/parameters.json. Extract the full ZIP.') from exc
_FIELDS = {item['key']: item for item in DEFINITIONS}
_DEFAULTS = {key: spec['default'] for key, spec in _FIELDS.items()}


def _require_object(value, name):
    if not isinstance(value, dict):
        raise ValueError(f'{name}  must be  JSON  object')


def _check_fields(value, allowed, name):
    for key in value:
        if key not in allowed:
            raise ValueError(f'{name}  unknown field  {key}')


def _params(value, name, *, category=None):
    _require_object(value, name)
    _check_fields(value, _FIELDS, name)
    result = {}
    for key, v in value.items():
        spec = _FIELDS[key]
        if category is not None and not spec['overridable']:
            raise ValueError(f'{name}  cannot override “{spec["label"]}”')
        if category is not None and category not in spec['appliesTo']:
            raise ValueError(f'{name}  does not use “{spec["label"]}”')
        number = type(v) in (int, float) and (type(v) is int or math.isfinite(v))
        if not number or (spec['type'] == 'integer' and type(v) is not int):
            required = 'integer' if spec['type'] == 'integer' else 'finite number'
            raise ValueError(f'{name}.{key} ({spec["label"]}) requires {required}')
        if not spec['min'] <= v <= spec['max']:
            raise ValueError(f'{name}.{key} ({spec["label"]}) range  '
                             f'{spec["min"]}  to  {spec["max"]} {spec["unit"]} ')
        result[key] = v
    return result


def normalize(profile):
    """Validate every key including inactive overrides, returning a fresh value."""
    _require_object(profile, 'Profile')
    _check_fields(profile, ('version', 'name', 'params', 'overrides', 'caseLibrary'), 'Profile')
    if type(profile.get('version')) is not int or profile['version'] != VERSION:
        raise ValueError('Unsupported version. Expected  version 1')
    name = profile.get('name')
    if not isinstance(name, str) or not name.strip() or len(name)>80:
        raise ValueError('Use a profile name up to  80  characters')
    params = _params(profile.get('params'), 'params')
    sections = profile.get('overrides', {})
    _require_object(sections, 'overrides')
    _check_fields(sections, CATEGORIES, 'overrides')
    overrides = {kind: _params(val, 'overrides.'+kind, category=kind)
                 for kind, val in sections.items()}
    if 'outlineOnly' not in params and 'eyelash' not in overrides:
        overrides['eyelash'] = {'density': .7}
    result = {'version': VERSION, 'name': name.strip(), 'params': _DEFAULTS | params,
              'overrides': overrides}
    if 'caseLibrary' in profile:
        library = profile['caseLibrary']
        if not isinstance(library, str) or len(library) > 256:
            raise ValueError('caseLibrary  must have at most  256  characters')
        result['caseLibrary'] = library
    return result


def from_job(opts):
    """Top-level v1 CLI parameters stay usable when no profile was provided."""
    if 'profile' in opts:
        return normalize(opts['profile'])
    values = {key: opts[key] for key in _FIELDS if key in opts}
    return normalize({'version': VERSION, 'name':'Default', 'params':values})


def for_category(normalized, category):
    """Resolve a global profile for one concrete geometry class."""
    if category not in CATEGORIES:
        raise ValueError(f'Invalid category  {category} Reading settings')
    return normalized['params'] | normalized['overrides'].get(category, {})


def schema():
    """Generate the published JSON Schema from the numeric parameter registry."""
    def numeric(spec, override):
        fields = {
            'title': spec['label'], 'description': spec['description'],
            'type': spec['type'], 'minimum': spec['min'], 'maximum': spec['max'],
            'x-unit': spec['unit'], 'x-step': spec['step']
        }
        if not override:
            fields['default'] = spec['default']
            fields['x-appliesTo'] = spec['appliesTo']
            fields['x-overridable'] = spec['overridable']
        return fields

    def block(fields):
        return {'type':'object', 'additionalProperties':False, 'properties':fields}

    definitions = {}
    sections = {}
    # Share identical override schemas. Applicability always comes from the
    # same parameter registry that the offline UI reads.
    for category, title in CATEGORIES.items():
        shape = block({key:numeric(v, True) for key,v in _FIELDS.items()
                       if v['overridable'] and category in v['appliesTo']})
        key = next((k for k,v in definitions.items() if v == shape), category+'Override')
        definitions[key] = shape
        sections[category] = {'$ref':'#/$defs/'+key, 'title':title}

    return {
        '$schema': 'https://json-schema.org/draft/2020-12/schema',
        'title': 'Zhidian profile v1',
        'required': ['version', 'name', 'params'],
        **block({
            'version': {'type': 'integer', 'const': VERSION},
            'name': {'type': 'string', 'minLength': 1, 'maxLength':80, 'pattern':r'\S'},
            'caseLibrary': {'type': 'string', 'maxLength':256,
                            'description':'Optional reference library ID.'},
            'params': block({k: numeric(v,False) for k,v in _FIELDS.items()}),
            'overrides': block(sections)
        }),
        '$defs': definitions
    }
