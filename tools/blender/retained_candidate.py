"""Replace a retained master only after its previous files were checked and copied."""
import json
import shutil

from asset_contract import require, sha


def preserve(target, root, refresh):
    """Copy the previous candidate to the qualification output.

    A refresh is needed when the canonical sources changed, so the previous files are checked against the hashes that
    they were retained with and not against the new sources.
    """
    if not target.exists() or not {p.name for p in target.iterdir()} - {'.gitattributes'}:
        return
    require(refresh, 'Existing candidate requires explicit --refresh after native qualification')
    lineage = json.loads((target / 'lineage.json').read_text(encoding='utf-8'))
    files = {x['path']: x['sha256'] for x in lineage['masters']} | {x['source']: x['sha256'] for x in lineage['exports']}
    require({p.name for p in target.iterdir()} | {'.gitattributes'} == {'.gitattributes', 'lineage.json'} | set(files),
            'Unknown candidate files; preserve them explicitly first')
    for name, expected in files.items():
        require(sha(target / name) == expected, f'Previous candidate file changed: {name}')
    shutil.copytree(target, root / 'previous-retained-candidate')
