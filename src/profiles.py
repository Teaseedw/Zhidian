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
    'eyelash': '睫毛',
    'normal': '普通部件', 'hair': '头发', 'jewel': '饰品', 'face': '面部细节',
    'body': '身体与衣物', 'skin': '大块底色', 'stroke': '细线', 'longHair': '长发'
}
PROFILE_DIR = ((Path(sys.executable) if getattr(sys, 'frozen', False)
                else Path(__file__)).resolve().parent.parent / 'profiles')
try:
    DEFINITIONS = json.loads((PROFILE_DIR / 'parameters.json').read_text('utf-8-sig'))
except (OSError, ValueError) as exc:
    raise ValueError('找不到有效的 profiles/parameters.json，请完整解压织点。') from exc
_FIELDS = {item['key']: item for item in DEFINITIONS}
_DEFAULTS = {key: spec['default'] for key, spec in _FIELDS.items()}


def _require_object(value, name):
    if not isinstance(value, dict):
        raise ValueError(f'{name} 应为 JSON 对象')


def _check_fields(value, allowed, name):
    for key in value:
        if key not in allowed:
            raise ValueError(f'{name} 含未知字段 {key}')


def _params(value, name, *, category=None):
    _require_object(value, name)
    _check_fields(value, _FIELDS, name)
    result = {}
    for key, v in value.items():
        spec = _FIELDS[key]
        if category is not None and not spec['overridable']:
            raise ValueError(f'{name} 不允许覆盖“{spec["label"]}”')
        if category is not None and category not in spec['appliesTo']:
            raise ValueError(f'{name} 不适用“{spec["label"]}”')
        number = type(v) in (int, float) and (type(v) is int or math.isfinite(v))
        if not number or (spec['type'] == 'integer' and type(v) is not int):
            required = '整数' if spec['type'] == 'integer' else '有限数字'
            raise ValueError(f'{name}.{key}（{spec["label"]}）应为{required}')
        if not spec['min'] <= v <= spec['max']:
            raise ValueError(f'{name}.{key}（{spec["label"]}）应在 '
                             f'{spec["min"]} 至 {spec["max"]} {spec["unit"]}之间')
        result[key] = v
    return result


def normalize(profile):
    """Validate every key including inactive overrides, returning a fresh value."""
    _require_object(profile, '配置')
    _check_fields(profile, ('version', 'name', 'params', 'overrides', 'caseLibrary'), '配置')
    if type(profile.get('version')) is not int or profile['version'] != VERSION:
        raise ValueError('不支持该配置版本，当前支持 version 1')
    name = profile.get('name')
    if not isinstance(name, str) or not name.strip() or len(name)>80:
        raise ValueError('配置名称不能为空，最多 80 个字符')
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
            raise ValueError('caseLibrary 应为不超过 256 个字符的字符串')
        result['caseLibrary'] = library
    return result


def from_job(opts):
    """Top-level v1 CLI parameters stay usable when no profile was provided."""
    if 'profile' in opts:
        return normalize(opts['profile'])
    values = {key: opts[key] for key in _FIELDS if key in opts}
    return normalize({'version': VERSION, 'name':'默认', 'params':values})


def for_category(normalized, category):
    """Resolve a global profile for one concrete geometry class."""
    if category not in CATEGORIES:
        raise ValueError(f'不能为类别 {category} 解析布点参数')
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
        'title': '织点个人布点配置 v1',
        'required': ['version', 'name', 'params'],
        **block({
            'version': {'type': 'integer', 'const': VERSION},
            'name': {'type': 'string', 'minLength': 1, 'maxLength':80, 'pattern':r'\S'},
            'caseLibrary': {'type': 'string', 'maxLength':256,
                            'description':'可选的个人案例库标识，只跟随配置保存。'},
            'params': block({k: numeric(v,False) for k,v in _FIELDS.items()}),
            'overrides': block(sections)
        }),
        '$defs': definitions
    }
