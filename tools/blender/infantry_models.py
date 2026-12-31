"""Builds the editable Directorate infantry masters and exports every runtime source from them.

--rebuild makes the masters again from infantry_shapes.py, infantry_poses.py and the painted atlas. Without arguments the saved
masters are opened and exported, so that changes made by hand in Blender reach the game. See docs/InfantrySkinAssets.md.
"""
import argparse
import json
import math
from pathlib import Path
import sys
import bpy
import numpy as np
from mathutils import Matrix, Vector
sys.path.insert(0, str(Path(__file__).resolve().parent))
import infantry_poses as poses
import infantry_shapes as shapes

FAMILIES = tuple(shapes.SQUADS)


def bones(family, member):
    """Only one soldier carries a launcher, so only he has a joint for it."""
    return tuple(bone for bone in shapes.BONES if bone != 'launcher' or shapes.SQUADS[family][member][0] in ('launcher', 'missile_gunner', 'mortar_gunner', 'air_gunner'))


def joints_of(family): return tuple(f'member_{member}_{bone}' for member in range(len(shapes.SQUADS[family])) for bone in bones(family, member))


KEY_STEP, FRAMES, RATE = 1, 24, 24
# Game space (left, up, forward) to Blender space (x, y, z).
TO_BLENDER = np.array(((1., 0, 0), (0, 0, -1), (0, 1, 0)))


def homogeneous(rotation, position):
    matrix = np.eye(4); matrix[:3, :3] = rotation; matrix[:3, 3] = position
    return matrix


def squad_space(member):
    """Metres of one figure to Blender coordinates of the squad."""
    x, z = poses.PLACES[member]
    return homogeneous(TO_BLENDER / poses.GAME_SCALE, TO_BLENDER @ (np.array((x, 0, z)) / poses.GAME_SCALE - (0, .5, 0)))


def bone_transform(pose, bone): return homogeneous(*pose[bone]) @ homogeneous(np.eye(3), -shapes.JOINTS[bone])


def squad_geometry(family, detail):
    """All figures in their bind pose, in game space, with weights for every joint of the squad."""
    parts = []; first = 0; names = joints_of(family)
    for member, (role, weapon) in enumerate(shapes.SQUADS[family]):
        whole = shapes.Mesh().join(*shapes.figure(role, weapon, detail, family == 'combat_engineer').values())
        positions, normals, uv, weights, indices = whole.finish()
        positions, normals = poses.apply(poses.bind_pose(weapon), positions, normals, weights)
        # The soles of the bind pose stand exactly on the ground.
        positions[:, 1] -= positions[:, 1].min()
        joints = np.zeros((len(positions), len(names)))
        for bone in bones(family, member): joints[:, names.index(f'member_{member}_{bone}')] = weights[:, shapes.BONES.index(bone)]
        parts.append((poses.to_game(positions, member), normals, uv, joints, indices + first)); first += len(positions)
    return [np.concatenate(items) for items in zip(*parts)]


def mesh_object(name, geometry, material, rig=None, joints=()):
    positions, normals, uv, weights, indices = geometry
    mesh = bpy.data.meshes.new(name); mesh.from_pydata((positions @ TO_BLENDER.T).tolist(), [], indices.tolist()); mesh.update()
    corners = indices.reshape(-1); layer = mesh.uv_layers.new(name='UVMap')
    layer.data.foreach_set('uv', np.column_stack((uv[corners, 0], 1 - uv[corners, 1])).astype(np.float32).reshape(-1))
    # Every vertex already has exactly one normal. Stored per corner they would differ by rounding, and every triangle would get tangents of its own.
    mesh.attributes.new('custom_normal', 'FLOAT_VECTOR', 'POINT').data.foreach_set('vector', (normals @ TO_BLENDER.T).astype(np.float32).reshape(-1)); mesh.materials.append(material)
    result = bpy.data.objects.new(name, mesh); bpy.context.collection.objects.link(result)
    if rig is None: return result
    for index, joint in enumerate(joints):
        group = result.vertex_groups.new(name=joint)
        for vertex in np.nonzero(weights[:, index] > .001)[0]: group.add([int(vertex)], float(weights[vertex, index]), 'REPLACE')
    result.parent = rig; modifier = result.modifiers.new('Infantry skin', 'ARMATURE'); modifier.object = rig
    return result


def surface_material(source):
    """Preview of the runtime material. The images are packed, so that the master opens on every computer."""
    folder = source / 'materials/directorate/surfaces/infantry'; material = bpy.data.materials.new('Directorate infantry'); material.use_nodes = True
    nodes, links = material.node_tree.nodes, material.node_tree.links; shader = nodes['Principled BSDF']; images = {}
    for index, (channel, space) in enumerate((('base_temperate', 'sRGB'), ('normal', 'Non-Color'), ('orm', 'Non-Color'))):
        image = bpy.data.images.load(str((folder / f'infantry_{channel}.png').resolve())); image.colorspace_settings.name = space; image.alpha_mode = 'CHANNEL_PACKED'; image.pack()
        image.filepath = f'//../../../../materials/directorate/surfaces/infantry/infantry_{channel}.png'
        node = nodes.new('ShaderNodeTexImage'); node.image = image; node.label = channel; node.location = (-900, 300 - 300 * index); images[channel] = node
    # Alpha is the share of the own colour. The rest takes the colour of the team, here cyan.
    team = nodes.new('ShaderNodeMix'); team.data_type = 'RGBA'; team.label = 'Team colour'; team.location = (-300, 300); team.inputs[6].default_value = (.09, .64, .83, 1)
    links.new(images['base_temperate'].outputs['Alpha'], team.inputs[0]); links.new(images['base_temperate'].outputs['Color'], team.inputs[7]); links.new(team.outputs[2], shader.inputs['Base Color'])
    normal = nodes.new('ShaderNodeNormalMap'); normal.location = (-300, 0); links.new(images['normal'].outputs['Color'], normal.inputs['Color']); links.new(normal.outputs['Normal'], shader.inputs['Normal'])
    split = nodes.new('ShaderNodeSeparateColor'); split.location = (-300, -300); links.new(images['orm'].outputs['Color'], split.inputs['Color'])
    links.new(split.outputs['Green'], shader.inputs['Roughness']); links.new(split.outputs['Blue'], shader.inputs['Metallic'])
    material['runtime_material'] = 'material.directorate.unit.infantry'
    return material


def build_rig(family):
    armature = bpy.data.armatures.new('InfantryRig'); rig = bpy.data.objects.new('InfantryRig', armature); bpy.context.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig; rig.select_set(True); bpy.ops.object.mode_set(mode='EDIT')
    tips = dict(head=(0, .2, 0), hand_left=shapes.ARM * .1, hand_right=shapes.ARM * (-1, 1, 1) * .1, foot_left=(0, -.03, .16), foot_right=(0, -.03, .16), weapon=(0, 0, .3), launcher=(0, -.3, 0), pelvis=(0, .1, 0), spine=(0, .37, 0))
    child = dict(neck='head', **{f'{a}_{side}': f'{b}_{side}' for a, b in (('upperarm', 'forearm'), ('forearm', 'hand'), ('thigh', 'shin'), ('shin', 'foot')) for side in ('left', 'right')})
    for member, (_, weapon) in enumerate(shapes.SQUADS[family]):
        bind = poses.bind_pose(weapon); space = squad_space(member)
        for bone in bones(family, member):
            start = shapes.JOINTS[bone]; end = shapes.JOINTS[child[bone]] if bone in child else start + np.array(tips[bone]); transform = space @ bone_transform(bind, bone)
            edit = armature.edit_bones.new(f'member_{member}_{bone}')
            edit.head = Vector((transform @ (*start, 1))[:3]); edit.tail = Vector((transform @ (*end, 1))[:3])
            if shapes.PARENTS[bone]: edit.parent = armature.edit_bones[f'member_{member}_{shapes.PARENTS[bone]}']
    bpy.ops.object.mode_set(mode='OBJECT')
    for bone in rig.pose.bones: bone.rotation_mode = 'QUATERNION'
    return rig


def author_actions(rig, family):
    rig.animation_data_create(); rests = {bone.name: np.array(bone.matrix_local) for bone in rig.data.bones}
    for action in poses.ACTIONS:
        rig.animation_data.action = None
        for bone in rig.pose.bones: bone.matrix_basis = Matrix()
        earlier = {}
        for frame in range(0, FRAMES + 1, KEY_STEP):
            for member, (role, weapon) in enumerate(shapes.SQUADS[family]):
                bind, pose = poses.bind_pose(weapon), poses.figure_pose(action, member, weapon, frame / FRAMES, role); space = squad_space(member); back = np.linalg.inv(space)
                moved = {bone: space @ bone_transform(pose, bone) @ np.linalg.inv(bone_transform(bind, bone)) @ back for bone in bones(family, member)}
                for bone in moved:
                    parent = shapes.PARENTS[bone]; name = f'member_{member}_{bone}'; rest = rests[name]; above = np.linalg.inv(moved[parent]) if parent else np.eye(4)
                    location, rotation, _ = Matrix(np.linalg.inv(rest) @ above @ moved[bone] @ rest).decompose()
                    if name in earlier and earlier[name].dot(rotation) < 0: rotation.negate()
                    earlier[name] = rotation; target = rig.pose.bones[name]; target.rotation_quaternion = rotation; target.keyframe_insert('rotation_quaternion', frame=frame)
                    # Only the hip and what the soldier carries change their place. All other joints just turn.
                    if bone in ('pelvis', 'weapon', 'launcher'): target.location = location; target.keyframe_insert('location', frame=frame)
                    elif location.length > 1e-4: raise ValueError(f'{action}: joint {name} leaves its parent by {location.length:.5f}.')
        authored = rig.animation_data.action; authored.name = action
        for curve in curves(authored):
            for point in curve.keyframe_points: point.interpolation = 'LINEAR'
        track = rig.animation_data.nla_tracks.new(); track.name = action; strip = track.strips.new(action, 0, authored); strip.name = action
        rig.animation_data.action = None
    for bone in rig.pose.bones: bone.matrix_basis = Matrix()


def curves(action): return [curve for layer in action.layers for strip in layer.strips for bag in strip.channelbags for curve in bag.fcurves]


def equipment(family, state, material):
    """What lies on the ground: a little when the squad is damaged, everything it carried when it is lost."""
    mesh = shapes.Mesh(); place = lambda shape, x, z, yaw=0., y=0., rotation=np.eye(3): mesh.join(shape.moved(shapes.turn((0, 1, 0), yaw) @ rotation, (x, y, z)))
    flat = shapes.turn((0, 0, 1), math.pi / 2); engineers = family == 'combat_engineer'; detail = 1
    pouch = lambda: shapes.block((0, .03, 0), (.11, .06, .14), 'pouch', shapes.PELVIS, .012)
    magazine = lambda: shapes.block((0, .015, 0), (.06, .03, .17), 'metal', shapes.PELVIS, .008)
    helmet = lambda: shapes.helmet(detail).moved(offset=(0, -1.62, 0))
    pack = lambda: shapes.block((0, .08, 0), (.30, .16, .40), 'pack', shapes.PELVIS, .04).join(shapes.tube((-.17, .09, .24), (.17, .09, .24), .055, 8, 'roll', shapes.PELVIS))
    place(pouch(), .55, .62, .7); place(magazine(), .42, .50, 2.); place(magazine(), -.30, .74, .4)
    if state != 'damaged': place(helmet(), -.42, .10, 1.1); place(pack(), .28, -.62, .5); place(pouch(), -.86, -.20, 1.8); place(magazine(), -.62, -.30, .9)
    if state == 'wreck':
        # The wounded soldier belongs to another squad.
        for member, (_, weapon) in enumerate(shapes.SQUADS[family][:1 if family == 'field_medic' else None]):
            x, z = poses.PLACES[member]; place(shapes.WEAPONS[weapon](detail), x + .18, z, .8 + 1.9 * member, .03 if weapon != 'machine_gun' else .07, flat)
            place(helmet(), x - .25, z + .22, 2. * member); place(pack(), x - .10, z - .28, 1.3 * member + .4)
        if engineers: place(shapes.tube((0, .02, -.4), (0, .02, .4), .014, 6, 'wood', shapes.PELVIS).join(shapes.block((0, .02, .48), (.17, .02, .2), 'steel', shapes.PELVIS)), .10, .95, 1.2)
        elif family == 'machine_gun_team':
            for x, z, yaw in ((-.20, -.95, .4), (.05, -1.02, 1.5), (.95, .55, 2.2)): place(shapes.ammunition_box(detail, shapes.PELVIS), x, z, yaw, .095)
        elif family == 'anti_tank_team':
            place(shapes.missile_launcher(detail), -.05, -1.0, 1.3, .07)
            for x, z, yaw in ((.55, -.85, .5), (.70, -.72, .9)): place(shapes.missile_tube(detail, shapes.PELVIS), x, z, yaw, .07)
        elif family == 'air_defence_team':
            place(shapes.seeker_launcher(detail), -.05, -1.0, 1.3, .12, shapes.turn((0, 0, 1), -.5))
            for x, z, yaw in ((.55, -.85, .5), (.70, -.72, .9)): place(shapes.seeker_tube(detail, shapes.PELVIS), x, z, yaw, .055)
        elif family == 'mortar_team':
            place(shapes.fallen_mortar(detail), -.05, -1.0, 1.3)
            for x, z, yaw in ((.55, -.85, .5), (.70, -.72, .9), (.42, -.66, 1.7)): place(shapes.mortar_bomb(detail, shapes.PELVIS), x, z, yaw, .04)
        elif family == 'recon_team':
            place(shapes.block((0, .08, 0), (.30, .16, .34), 'polymer', shapes.PELVIS, .02).join(shapes.tube((.1, .14, .17), (.2, .05, 1.0), .008, 4, 'polymer', shapes.PELVIS)), -.05, -1.0, 1.3)
        elif family == 'assault_squad':
            for x, z, yaw in ((-.15, -1.0, 1.1), (.95, .45, 2.4)): place(shapes.pole_charge(detail, shapes.PELVIS).moved(shapes.turn((1, 0, 0), math.pi / 2)), x, z, yaw, .06)
        elif family == 'marksman_team':
            place(shapes.tube((0, .05, -.18), (0, .05, .16), .042, 8, 'polymer', shapes.PELVIS).join(shapes.tube((0, .05, .15), (0, .05, .27), .056, 8, 'polymer', shapes.PELVIS)), -.05, -1.0, 1.3)
        elif family == 'drone_team':
            for x, z, yaw, height in ((-.05, -1.0, 1.3, .09), (.55, -.80, .4, .09), (-.75, .45, 2.2, .09)): place(shapes.packed_drone(detail, shapes.PELVIS), x, z, yaw, height)
            place(shapes.block((0, .06, 0), (.27, .12, .12), 'paint', shapes.PELVIS, .012), .30, -1.15, .7)
        elif family == 'field_medic':
            place(shapes.medical_case(detail), .30, -.55, .9, .08, flat); place(pouch(), .62, -.30, 2.2)
        else: place(shapes.launcher(detail), -.05, -1.0, 1.3, .06)
    positions, normals, uv, _, indices = mesh.finish()
    positions[:, 1] -= positions[:, 1].min()
    return mesh_object(f'{family}_{state}', (positions / poses.GAME_SCALE - (0, .5, 0), normals, uv, None, indices), material)


def export(path, objects, animations=False):
    # Materials stay placeholders: the runtime material owns the compiled maps, a copy in every file would only waste space.
    path.parent.mkdir(parents=True, exist_ok=True); bpy.ops.object.select_all(action='DESELECT')
    for item in objects: item.hide_set(False); item.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.export_scene.gltf(filepath=str(path), export_format='GLB', use_selection=True, export_animations=animations, export_animation_mode='NLA_TRACKS', export_force_sampling=True,
        export_frame_range=True, export_optimize_animation_size=True, export_skins=objects[0].type == 'ARMATURE', export_all_influences=False, export_tangents=True, export_materials='PLACEHOLDER',
        export_cameras=False, export_lights=False)
    if objects[0].type == 'ARMATURE': drop_scale(path)


def drop_scale(path):
    """No joint ever changes its size. Blender still writes a scale, which misses 1 by rounding for joints that point straight down."""
    data = path.read_bytes(); length = int.from_bytes(data[12:16], 'little'); gltf = json.loads(data[20:20 + length])
    for node in gltf['nodes']:
        if any(abs(value - 1) > 1e-4 for value in node.pop('scale', ())): raise ValueError(f'{path.name}: joint {node["name"]} has a scale.')
    for animation in gltf.get('animations', ()): animation['channels'] = [channel for channel in animation['channels'] if channel['target']['path'] != 'scale']
    text = json.dumps(gltf, separators=(',', ':')).encode(); text += b' ' * (-len(text) % 4); rest = data[20 + length:]
    path.write_bytes(data[:8] + (20 + len(text) + len(rest)).to_bytes(4, 'little') + len(text).to_bytes(4, 'little') + data[16:20] + text + rest)


def export_family(output, family):
    rig = bpy.data.objects['InfantryRig']
    for track in rig.animation_data.nla_tracks: track.mute = False
    rig.animation_data.use_nla = False; bpy.context.scene.frame_set(0)
    for detail in range(3): export(output / f'{family}{f"_lod{detail}" if detail else ""}.glb', [rig, bpy.data.objects[f'Squad_LOD{detail}']], detail == 0)
    for state in ('damaged', 'critical', 'wreck'): export(output / f'{family}_{state}.glb', [bpy.data.objects[f'{family}_{state}']])


def rebuild_family(source, output, family):
    bpy.ops.wm.read_factory_settings(use_empty=True); scene = bpy.context.scene; scene.render.fps = RATE; scene.frame_start, scene.frame_end = 0, FRAMES
    material = surface_material(source); rig = build_rig(family)
    for detail in range(3): mesh_object(f'Squad_LOD{detail}', squad_geometry(family, detail), material, rig, joints_of(family)).hide_set(detail > 0)
    author_actions(rig, family)
    for state in ('damaged', 'critical', 'wreck'): equipment(family, state, material).hide_set(True)
    bpy.ops.wm.save_as_mainfile(filepath=str(output / f'{family}.blend'), relative_remap=False, compress=True)
    export_family(output, family)


def rebuild_weapons(source, output):
    """All weapons beside each other, for new roles and later animations."""
    bpy.ops.wm.read_factory_settings(use_empty=True); material = surface_material(source); objects = {}
    for index, (name, weapon) in enumerate(shapes.WEAPONS.items()):
        for detail in range(3):
            positions, normals, uv, _, indices = weapon(detail).finish(); objects[name, detail] = item = mesh_object(f'{name}_LOD{detail}', (positions, normals, uv, None, indices), material)
            item.location = (index * 1.2, 0, 0); item.hide_set(detail > 0)
    bpy.ops.wm.save_as_mainfile(filepath=str(output / 'weapons.blend'), relative_remap=False, compress=True)


def summary(family):
    result = {}
    for item in bpy.data.objects:
        if item.type == 'MESH': result[item.name] = dict(triangles=len(item.data.loop_triangles) or len(item.data.polygons), vertices=len(item.data.vertices))
    return dict(family=family, bones=len(bpy.data.objects['InfantryRig'].data.bones), actions=list(poses.ACTIONS), meshes=result)


def export_edited_copy(output, family):
    """Shows that a saved key can be changed and reaches the exported clip. The copy is not part of the product."""
    rig = bpy.data.objects['InfantryRig']; curve = next(c for c in curves(rig.animation_data.nla_tracks[0].strips[0].action) if c.data_path.endswith('rotation_quaternion') and c.array_index == 1)
    point = curve.keyframe_points[1]; original = point.co.y; point.co.y = original + .002
    export(output / f'{family}-edited.glb', [rig, bpy.data.objects['Squad_LOD0']], True); point.co.y = original


def samples():
    """Joint positions straight from the pose functions, without Blender. The tests of the game compare its own playback with them."""
    families = []
    for family, figures in shapes.SQUADS.items():
        rows = []
        for action in poses.ACTIONS:
            for frame in (0, 10, 18, 24):
                for member, (role, weapon) in enumerate(figures):
                    bind, pose = poses.bind_pose(weapon), poses.figure_pose(action, member, weapon, frame / FRAMES, role)
                    for bone in bones(family, member):
                        rows.append(dict(action=action, seconds=frame / RATE, joint=f'member_{member}_{bone}', bind=[round(float(v), 6) for v in poses.to_game(bind[bone][1], member)],
                                         position=[round(float(v), 6) for v in poses.to_game(pose[bone][1], member)]))
        families.append(dict(family=family, samples=rows))
    return dict(families=families)


def main():
    parser = argparse.ArgumentParser(description=__doc__); parser.add_argument('--request', required=True)
    arguments = parser.parse_args(sys.argv[sys.argv.index('--') + 1:]); request = json.loads(Path(arguments.request).read_text(encoding='utf-8-sig'))
    source, output = Path(request['inputRoot']), Path(request['outputRoot']); rebuild = '--rebuild' in request.get('arguments', []); reports = []
    for family in FAMILIES:
        if rebuild: rebuild_family(source, output, family)
        else:
            bpy.ops.wm.open_mainfile(filepath=str(source / f'units/directorate/authoring/infantry/{family}.blend'), load_ui=False, use_scripts=False)
            export_family(output, family); export_edited_copy(output, family)
        reports.append(summary(family))
    if rebuild:
        rebuild_weapons(source, output); (output / 'samples.json').write_text(json.dumps(samples(), separators=(',', ':')) + '\n', encoding='utf-8', newline='\n')
    (output / 'rig-report.json').write_text(json.dumps(dict(blender=bpy.app.version_string, families=reports), indent=2) + '\n', encoding='utf-8', newline='\n')


if __name__ == '__main__': main()
