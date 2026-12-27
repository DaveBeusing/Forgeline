"""Write the models and definitions of the authoring scripts next to this file."""
import json
import struct
import numpy as np


def pack(mesh, path, generator='ForgeLine settlement authoring'):
    """Binary glTF with one material slot."""
    positions, normals = np.asarray(mesh.positions, '<f4'), np.asarray(mesh.normals, '<f4')
    uvs, indices = np.asarray(mesh.uvs, '<f4'), np.asarray(mesh.indices, '<u4')
    # Equal corners share one vertex.
    rows = np.round(np.hstack((positions, normals, uvs)), 5)
    _, first, inverse = np.unique(rows, axis=0, return_index=True, return_inverse=True)
    order = np.argsort(first)
    rank = np.empty_like(order)
    rank[order] = np.arange(len(order))
    first, indices = first[order], rank[inverse.reshape(-1)[indices]].astype('<u4')
    triangles = indices.reshape(-1, 3)
    corners = positions[first][triangles]
    area = np.linalg.norm(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]), axis=1)
    indices = triangles[area > 1e-7].reshape(-1)
    arrays = (positions[first], normals[first], uvs[first], indices)
    blob, views, accessors = b'', [], []
    for array, kind, component in zip(arrays, ('VEC3', 'VEC3', 'VEC2', 'SCALAR'), (5126, 5126, 5126, 5125)):
        data = array.tobytes()
        views.append(dict(buffer=0, byteOffset=len(blob), byteLength=len(data), target=34963 if kind == 'SCALAR' else 34962))
        accessor = dict(bufferView=len(views) - 1, componentType=component, count=len(array), type=kind)
        if len(accessors) == 0:
            accessor.update(min=array.min(0).tolist(), max=array.max(0).tolist())
        accessors.append(accessor)
        blob += data
    document = dict(asset=dict(version='2.0', generator=generator), scene=0,
                    scenes=[dict(nodes=[0])], nodes=[dict(mesh=0)], buffers=[dict(byteLength=len(blob))],
                    bufferViews=views, accessors=accessors,
                    meshes=[dict(name=path.stem, primitives=[dict(attributes=dict(POSITION=0, NORMAL=1, TEXCOORD_0=2), indices=3, mode=4)])])
    text = json.dumps(document, separators=(',', ':')).encode()
    text += b' ' * (-len(text) % 4)
    path.write_bytes(struct.pack('<4sII', b'glTF', 2, 28 + len(text) + len(blob)) +
                     struct.pack('<I4s', len(text), b'JSON') + text + struct.pack('<I4s', len(blob), b'BIN\0') + blob)
    return len(indices) // 3


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + '\n', encoding='utf-8', newline='\n')
