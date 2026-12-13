"""
Generates Expanded Frontier's stylised low-poly models and exports them as .glb.

Run headless from the repository root:
    blender -b --factory-startup --python tools/blender/build_models.py -- game/assets/models

Conventions (match the game code):
  * 1 Blender unit = 1 game unit. Ships are modelled at their in-game size.
  * Ships point their nose along +X, with +Z up. The glTF exporter turns +Z into Godot's +Y.
  * Material names matter: "Hull", "Accent" (recoloured per faction in game), "Dark", "Glow" (engines),
    "Rock" and "Planet" are looked up by name in the game.
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Vector

OUT = sys.argv[sys.argv.index("--") + 1] if "--" in sys.argv else "game/assets/models"
os.makedirs(OUT, exist_ok=True)

# ----------------------------------------------------------------------------- helpers


def reset():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    for coll in (bpy.data.meshes, bpy.data.materials):
        for item in list(coll):
            if item.users == 0:
                coll.remove(item)


def material(name, color, emission=None, metallic=0.3, roughness=0.55):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (*color, 1)
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    if emission:
        key = "Emission Color" if "Emission Color" in bsdf.inputs else "Emission"
        bsdf.inputs[key].default_value = (*emission, 1)
        bsdf.inputs["Emission Strength"].default_value = 4.0
    return mat


def mats():
    return {
        "Hull": material("Hull", (0.72, 0.74, 0.78)),
        "Accent": material("Accent", (0.85, 0.55, 0.15)),
        "Dark": material("Dark", (0.12, 0.14, 0.18), metallic=0.1, roughness=0.3),
        "Glow": material("Glow", (0.4, 0.8, 1.0), emission=(0.4, 0.8, 1.0)),
        "Rock": material("Rock", (0.24, 0.2, 0.17), metallic=0.0, roughness=0.95),
        "Planet": material("Planet", (1, 1, 1), metallic=0.0, roughness=0.9),
        "Panel": material("Panel", (0.15, 0.25, 0.55), metallic=0.6, roughness=0.25),
    }


def finish(obj, mat):
    obj.data.materials.clear()
    obj.data.materials.append(mat)
    for poly in obj.data.polygons:
        poly.use_smooth = False
    return obj


def box(size, loc=(0, 0, 0), mat=None, rot=(0, 0, 0), taper=None):
    """Box; `taper` = (scale_y, scale_z) applied to the +X end to make wedge shapes."""
    bpy.ops.mesh.primitive_cube_add(size=1, location=loc, rotation=rot)
    o = bpy.context.active_object
    o.scale = size
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    if taper:
        for v in o.data.vertices:
            if v.co.x > 0:
                v.co.y *= taper[0]
                v.co.z *= taper[1]
    return finish(o, mat)


def cone(r1, r2, depth, loc, axis="X", verts=6, mat=None):
    rot = {"X": (0, math.pi / 2, 0), "Y": (math.pi / 2, 0, 0), "Z": (0, 0, 0)}[axis]
    bpy.ops.mesh.primitive_cone_add(vertices=verts, radius1=r1, radius2=r2, depth=depth, location=loc, rotation=rot)
    return finish(bpy.context.active_object, mat)


def cyl(r, depth, loc, axis="Z", verts=8, mat=None):
    rot = {"X": (0, math.pi / 2, 0), "Y": (math.pi / 2, 0, 0), "Z": (0, 0, 0)}[axis]
    bpy.ops.mesh.primitive_cylinder_add(vertices=verts, radius=r, depth=depth, location=loc, rotation=rot)
    return finish(bpy.context.active_object, mat)


def torus(major, minor, loc=(0, 0, 0), major_seg=16, minor_seg=6, mat=None, rot=(0, 0, 0)):
    bpy.ops.mesh.primitive_torus_add(major_radius=major, minor_radius=minor, major_segments=major_seg,
                                     minor_segments=minor_seg, location=loc, rotation=rot)
    return finish(bpy.context.active_object, mat)


def ico(r, loc=(0, 0, 0), subdiv=1, mat=None):
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=subdiv, radius=r, location=loc)
    return finish(bpy.context.active_object, mat)


def wing(span, chord, thick, root, sweep, mat, side):
    """A flat swept wing panel attached at `root`, extending to +/-Y."""
    o = box((chord, span, thick), (root[0] - sweep / 2, root[1] + side * span / 2, root[2]), mat)
    for v in o.data.vertices:
        if v.co.y * side > 0:  # tip
            v.co.x -= sweep / 2
            v.co.x *= 0.55
    return o


def mirror_pair(fn):
    return [fn(1), fn(-1)]


def export(name):
    objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    bpy.ops.object.join()
    obj = bpy.context.active_object
    obj.name = name
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    # Weld coincident verts but keep flat shading for the faceted low-poly look.
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.0005)
    bm.to_mesh(obj.data)
    bm.free()
    path = os.path.join(OUT, f"{name}.glb")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_apply=True,
                              export_yup=True)
    print(f"exported {path}  ({len(obj.data.polygons)} faces)")


# ----------------------------------------------------------------------------- ships


def greebles(x0, x1, y0, y1, z, n, size, mats_, seed, up=True):
    """Scatter small blocks over a rectangle at height z: the surface clutter of a working machine."""
    rnd = random.Random(seed)
    for _ in range(n):
        sx, sy, sz = (rnd.uniform(0.4, 1.0) * size, rnd.uniform(0.4, 1.0) * size, rnd.uniform(0.2, 0.6) * size)
        box((sx, sy, sz), (rnd.uniform(x0, x1), rnd.uniform(y0, y1), z + (sz / 2 if up else -sz / 2)), rnd.choice(mats_))


def sparrow():
    """Starter fighter, neutral industrial: boxy fuselage, intakes, wingtip guns, one big engine."""
    reset(); m = mats()
    box((3.0, 0.85, 0.65), (0.1, 0, 0), m["Hull"], taper=(0.45, 0.5))             # fuselage
    cone(0.3, 0.0, 1.0, (2.1, 0, 0), "X", 6, m["Hull"])                           # nose
    box((1.0, 0.5, 0.3), (0.55, 0, 0.42), m["Dark"], taper=(0.5, 0.4))             # canopy
    mirror_pair(lambda s: box((0.9, 0.3, 0.4), (0.2, s * 0.52, -0.05), m["Dark"], taper=(0.8, 0.7)))   # intakes
    mirror_pair(lambda s: wing(1.8, 1.4, 0.1, (-0.3, s * 0.42, -0.08), 0.8, m["Hull"], s))
    mirror_pair(lambda s: box((0.9, 0.11, 0.14), (-0.75, s * 1.45, -0.02), m["Accent"]))  # wing stripes
    mirror_pair(lambda s: cyl(0.09, 1.5, (0.1, s * 1.95, -0.05), "X", 6, m["Dark"]))      # wingtip guns
    box((0.8, 0.07, 0.65), (-1.05, 0, 0.5), m["Accent"], taper=(1, 0.4))           # tail fin
    box((0.9, 0.8, 0.6), (-1.45, 0, 0), m["Dark"])                                 # engine block
    cyl(0.28, 0.2, (-1.95, 0, 0), "X", 10, m["Dark"])
    cyl(0.22, 0.1, (-2.05, 0, 0), "X", 10, m["Glow"])
    box((0.05, 0.05, 0.4), (0.0, 0.15, 0.5), m["Dark"])                           # antenna
    greebles(-1.2, 0.4, -0.25, 0.25, 0.32, 5, 0.18, [m["Dark"], m["Hull"]], 11)
    export("sparrow")


def mule():
    """Hauler, industrial used-future: cab, exposed truss spine, framed containers, big round thrusters, radiators."""
    reset(); m = mats()
    box((1.8, 1.5, 1.2), (2.6, 0, 0.1), m["Hull"], taper=(0.72, 0.7))             # cab
    box((0.5, 1.2, 0.35), (3.25, 0, 0.42), m["Dark"], taper=(0.75, 0.6))           # window band
    box((0.8, 0.9, 0.3), (2.2, 0, 0.8), m["Hull"])                                 # cab roof module
    cyl(0.04, 0.9, (1.9, 0.3, 1.3), "Z", 4, m["Dark"])                             # mast
    cone(0.28, 0.02, 0.15, (1.9, 0.3, 1.75), "Z", 8, m["Dark"])                    # dish
    box((5.8, 0.42, 0.42), (-0.6, 0, 0), m["Dark"])                                # truss spine
    for x in [1.6 - 0.8 * i for i in range(7)]:
        box((0.08, 0.6, 0.6), (x, 0, 0), m["Dark"])                                # spine ribs
    for i, x in enumerate((0.9, -0.7, -2.3)):                                      # framed cargo containers
        for sgn in (1, -1):
            box((1.4, 1.05, 1.05), (x, sgn * 0.85, 0), m["Accent"] if i == 1 else m["Hull"])
            for dx in (-0.66, 0.66):
                box((0.1, 1.12, 1.12), (x + dx, sgn * 0.85, 0), m["Dark"])          # container frames
    box((1.1, 2.1, 0.9), (-3.4, 0, 0), m["Hull"])                                  # engine section
    for sgn in (1, -1):
        cyl(0.48, 0.7, (-4.1, sgn * 0.6, 0), "X", 12, m["Dark"])                  # thruster bells
        cyl(0.36, 0.1, (-4.47, sgn * 0.6, 0), "X", 12, m["Glow"])
        box((1.2, 0.05, 0.7), (-3.4, sgn * 1.25, 0.55), m["Hull"], rot=(sgn * 0.5, 0, 0))  # radiator fins
    cyl(0.35, 0.3, (0.9, 0, 0.75), "Z", 8, m["Dark"])                              # turret
    box((0.8, 0.12, 0.12), (1.3, 0, 0.9), m["Dark"])
    greebles(-3.9, -2.9, -0.8, 0.8, 0.45, 8, 0.22, [m["Dark"], m["Hull"]], 21)
    export("mule")


def wasp():
    """Pirate raider, cobbled together: forward-swept blades, bolted-on armour, exposed engines, a ram spike."""
    reset(); m = mats()
    box((3.0, 0.8, 0.6), (0.3, 0, 0), m["Dark"], taper=(0.25, 0.4))
    cone(0.3, 0.0, 1.5, (2.5, 0, 0), "X", 4, m["Accent"])                          # ram spike
    box((0.9, 0.45, 0.3), (0.5, 0, 0.38), m["Glow"], taper=(0.5, 0.5))             # lit canopy
    for s in (1, -1):
        o = box((1.2, 2.0, 0.1), (-0.3, s * 1.2, 0), m["Hull"])
        for v in o.data.vertices:
            if v.co.y * s > 0:
                v.co.x += 1.2
        box((1.6, 0.1, 0.12), (0.7, s * 2.15, 0), m["Accent"])
        box((0.9, 0.1, 0.5), (-0.9, s * 0.55, 0.3), m["Accent"], taper=(1, 0.3))
    rnd = random.Random(5)
    for _ in range(6):                                                             # mismatched armour patches
        x, y = rnd.uniform(-1.0, 1.2), rnd.uniform(-1.6, 1.6)
        box((rnd.uniform(0.4, 0.8), rnd.uniform(0.3, 0.6), 0.08), (x, y, 0.09 if abs(y) > 0.45 else 0.33),
            rnd.choice([m["Hull"], m["Dark"]]), rot=(0, 0, rnd.uniform(-0.3, 0.3)))
    box((0.5, 0.3, 0.25), (1.1, 0.25, 0.32), m["Hull"], rot=(0, 0, 0.2))           # lopsided armour block
    for s in (1, -1):
        cyl(0.25, 0.8, (-1.45, s * 0.35, 0), "X", 8, m["Dark"])
        cyl(0.18, 0.1, (-1.88, s * 0.35, 0), "X", 8, m["Glow"])
        cyl(0.05, 1.4, (-0.7, s * 0.6, 0.2), "X", 4, m["Dark"])                   # exposed fuel lines
    export("wasp")


def lancer():
    """Patrol gunship, clean naval: armoured wedge, bridge tower, sensor dome, spinal gun, keel fin."""
    reset(); m = mats()
    box((4.6, 1.3, 0.8), (0.2, 0, 0), m["Hull"], taper=(0.35, 0.55))              # armoured wedge
    cone(0.36, 0.0, 1.0, (3.0, 0, 0), "X", 6, m["Hull"])
    box((2.4, 0.9, 0.35), (-0.4, 0, 0.55), m["Hull"], taper=(0.55, 0.6))           # dorsal superstructure
    box((0.7, 0.6, 0.45), (-0.6, 0, 0.9), m["Hull"], taper=(0.7, 0.8))             # bridge tower
    box((0.12, 0.5, 0.12), (-0.26, 0, 0.98), m["Dark"])                            # bridge windows
    ico(0.22, (-1.1, 0, 0.95), 1, m["Hull"])                                       # sensor dome
    box((3.6, 0.22, 0.22), (1.7, 0, 0.5), m["Dark"])                               # spinal gun
    box((0.6, 0.4, 0.3), (0.2, 0, 0.62), m["Dark"])                                # gun mantlet
    box((2.8, 0.06, 0.5), (-0.2, 0, -0.55), m["Accent"], taper=(1, 0.4))           # keel fin
    for s in (1, -1):
        box((2.6, 0.7, 0.55), (-0.5, s * 1.35, -0.1), m["Hull"], taper=(0.55, 0.65))  # side pods
        box((2.2, 0.14, 0.18), (-0.5, s * 1.73, -0.1), m["Accent"])                # pod stripes
        box((1.0, 0.9, 0.1), (-0.6, s * 0.8, -0.1), m["Hull"])
        cyl(0.32, 0.5, (-2.0, s * 1.35, -0.1), "X", 10, m["Dark"])
        cyl(0.25, 0.1, (-2.28, s * 1.35, -0.1), "X", 10, m["Glow"])
        box((0.5, 0.1, 0.3), (0.9, s * 0.45, 0.35), m["Accent"])                  # bow roundel plates
    cyl(0.3, 0.3, (-1.6, 0, 0.45), "Z", 8, m["Dark"])                              # aft turret
    box((0.7, 0.1, 0.1), (-1.2, 0, 0.57), m["Dark"])
    export("lancer")


def corsair():
    """Heavy multirole, favoured by pirate captains: a gunship hull under patched plates, twin guns, engine cluster."""
    reset(); m = mats()
    box((6.0, 2.0, 1.0), (0, 0, 0), m["Hull"], taper=(0.35, 0.6))
    box((4.0, 1.4, 0.7), (-0.4, 0, 0.75), m["Hull"], taper=(0.5, 0.6))
    box((1.2, 0.8, 0.4), (0.9, 0, 1.2), m["Dark"], taper=(0.6, 0.5))               # bridge
    cone(0.55, 0.0, 1.4, (3.6, 0, 0), "X", 6, m["Hull"])
    rnd = random.Random(9)
    for _ in range(7):                                                             # welded-on armour plates
        x, y = rnd.uniform(-2.2, 1.8), rnd.uniform(-0.9, 0.9)
        box((rnd.uniform(0.6, 1.2), rnd.uniform(0.4, 0.8), 0.1), (x, y, 1.13 if abs(y) < 0.6 and x < 1.4 else 0.55),
            rnd.choice([m["Hull"], m["Dark"]]), rot=(0, 0, rnd.uniform(-0.25, 0.25)))
    for s in (1, -1):
        box((3.4, 0.3, 0.3), (1.6, s * 0.75, -0.2), m["Dark"])                    # twin heavy guns
        cyl(0.2, 0.4, (3.4, s * 0.75, -0.2), "X", 6, m["Dark"])                   # muzzle brakes
        box((4.5, 0.2, 0.25), (-0.4, s * 1.05, 0.25), m["Accent"])
        o = box((2.0, 1.6, 0.18), (-1.3, s * 1.7, -0.2), m["Hull"])
        for v in o.data.vertices:
            if v.co.y * s > 0:
                v.co.x -= 0.6
        cyl(0.3, 0.3, (-0.6, s * 1.9, 0.0), "Z", 8, m["Dark"])                    # wing turrets
        box((0.6, 0.1, 0.1), (-0.25, s * 1.9, 0.12), m["Dark"])
        cyl(0.45, 0.8, (-3.2, s * 0.6, 0), "X", 10, m["Dark"])
        cyl(0.36, 0.1, (-3.62, s * 0.6, 0), "X", 10, m["Glow"])
        box((1.4, 0.06, 0.8), (-2.4, s * 1.1, 0.7), m["Dark"], rot=(s * 0.35, 0, 0))   # radiators
    cyl(0.3, 0.6, (-3.3, 0, 0.35), "X", 8, m["Dark"])                              # centre engine
    cyl(0.22, 0.1, (-3.62, 0, 0.35), "X", 8, m["Glow"])
    greebles(-2.2, 0.0, -0.5, 0.5, 1.1, 8, 0.25, [m["Dark"], m["Hull"]], 31)
    export("corsair")


# ----------------------------------------------------------------------------- world objects
# Stations, dens and gates are landmarks: their bulk sits well below the play plane (z = 0), so ships fly over them.
# Only the docking hub reaches the plane, inside the simulation's station collision radius (8 units).


def station():
    reset(); m = mats()
    # Docking hub at flight level.
    cyl(5.5, 3.0, (0, 0, -0.8), "Z", 16, m["Hull"])
    cone(5.5, 2.6, 1.4, (0, 0, 1.4), "Z", 16, m["Hull"])
    torus(6.0, 0.45, (0, 0, -0.2), 32, 6, m["Accent"])                             # docking collar
    for i in range(6):
        a = i * math.pi / 3
        ico(0.3, (math.cos(a) * 6.5, math.sin(a) * 6.5, -0.2), 1, m["Glow"])       # approach lights
    for i in range(3):
        a = i * 2 * math.pi / 3 + 0.4
        box((2.0, 1.0, 1.0), (math.cos(a) * 6.6, math.sin(a) * 6.6, -0.6), m["Dark"], rot=(0, 0, a))   # docking ports
    cyl(0.25, 3.5, (0, 0, 3.6), "Z", 6, m["Dark"])                                 # mast
    ico(0.45, (0, 0, 5.4), 1, m["Glow"])
    # Spine down to the main structure.
    cyl(2.4, 44.0, (0, 0, -24.0), "Z", 12, m["Dark"])
    for z in (-8.0, -16.0, -30.0, -38.0):
        cyl(3.2, 2.0, (0, 0, z), "Z", 12, m["Hull"])                               # spine modules
    # Habitat ring with hab blocks and spokes.
    torus(26.0, 2.3, (0, 0, -22.0), 64, 8, m["Hull"])
    torus(26.0, 2.4, (0, 0, -22.0), 64, 4, m["Accent"], rot=(0, 0, math.pi / 64))
    for i in range(12):
        a = i * math.pi / 6
        box((4.0, 3.2, 3.2), (math.cos(a) * 26.0, math.sin(a) * 26.0, -22.0), m["Hull"], rot=(0, 0, a + math.pi / 2))
    for i in range(6):
        a = i * math.pi / 3 + math.pi / 6
        box((23.0, 1.1, 1.1), (math.cos(a) * 13.5, math.sin(a) * 13.5, -22.0), m["Dark"], rot=(0, 0, a))
    # Solar arrays on a long truss.
    for s in (1, -1):
        box((1.2, 44.0, 1.2), (0, s * 22.0, -32.0), m["Dark"])
        for k in range(3):
            box((9.0, 11.0, 0.3), (0, s * (18.0 + k * 12.0), -32.0), m["Panel"])
    # Radiator fins and lower module cluster.
    for i in range(4):
        a = i * math.pi / 2
        box((0.4, 7.0, 12.0), (math.cos(a) * 6.0, math.sin(a) * 6.0, -12.0), m["Hull"], rot=(0, 0, a + math.pi / 2))
    rnd = random.Random(3)
    for _ in range(10):
        a = rnd.uniform(0, math.tau); r = rnd.uniform(3.0, 6.0)
        box((rnd.uniform(2, 4), rnd.uniform(2, 4), rnd.uniform(2, 5)), (math.cos(a) * r, math.sin(a) * r, rnd.uniform(-46, -40)),
            rnd.choice([m["Hull"], m["Dark"], m["Hull"]]))
    greebles(-4, 4, -4, 4, 0.7, 10, 0.8, [m["Dark"], m["Hull"]], 41)
    export("station")


def pirate_den():
    reset(); m = mats()
    rnd = random.Random(7)
    # A hollowed asteroid below the plane, with a crude docking platform at flight level.
    rock = ico(18.0, (0, 0, -24.0), 3, m["Rock"])
    for v in rock.data.vertices:
        v.co = Vector((0, 0, -24.0)) + (v.co - Vector((0, 0, -24.0))) * rnd.uniform(0.8, 1.15)
    cyl(5.5, 1.0, (0, 0, -0.8), "Z", 10, m["Hull"])                                # landing platform
    cyl(1.6, 9.0, (0, 0, -5.5), "Z", 8, m["Dark"])                                 # platform pylon
    for i in range(5):
        a = i * 2 * math.pi / 5 + 0.3
        box((3.0, 2.4, 2.0), (math.cos(a) * 13.0, math.sin(a) * 13.0, -10.0 + rnd.uniform(-1, 2)),
            m["Hull"] if i % 2 else m["Dark"], rot=(0, 0, a))                       # shacks dug into the rock
    for i in range(3):
        a = i * 2 * math.pi / 3
        box((7.0, 0.7, 0.7), (math.cos(a) * 9.0, math.sin(a) * 9.0, -3.0), m["Dark"], rot=(0, 0, a))   # gantries
        cyl(0.7, 0.4, (math.cos(a) * 12.5, math.sin(a) * 12.5, -3.0), "Z", 6, m["Accent"])
        cyl(0.4, 6.0, (math.cos(a + 1) * 11.0, math.sin(a + 1) * 11.0, -6.5), "Z", 6, m["Dark"])  # gun towers
        box((1.4, 1.0, 0.8), (math.cos(a + 1) * 11.0, math.sin(a + 1) * 11.0, -3.2), m["Hull"])
    cyl(0.4, 8.0, (4.0, 3.0, 0.0), "Z", 6, m["Dark"])                              # antenna
    ico(0.6, (4.0, 3.0, 4.2), 1, m["Accent"])
    export("pirate_den")


def jump_gate():
    reset(); m = mats()
    # A large upright ring that ships fly through; the game turns it toward the target system.
    c = (0, 0, -3.0)
    torus(14.0, 1.4, c, 32, 6, m["Hull"], rot=(0, math.pi / 2, 0))
    torus(12.8, 0.4, c, 48, 4, m["Glow"], rot=(0, math.pi / 2, 0))
    for i in range(8):
        a = i * math.pi / 4
        box((2.6, 2.2, 3.4), (0, math.cos(a) * 14.6, -3.0 + math.sin(a) * 14.6), m["Accent"] if i % 2 else m["Dark"], rot=(a, 0, 0))
    box((3.0, 3.0, 22.0), (0, 0, -28.0), m["Dark"])                                # pylon
    for s in (1, -1):
        box((1.4, 1.4, 20.0), (0, s * 6.0, -24.0), m["Dark"], rot=(s * 0.35, 0, 0))   # struts
    box((8.0, 8.0, 2.0), (0, 0, -39.0), m["Hull"])                                 # base
    greebles(-3.5, 3.5, -3.5, 3.5, -38.0, 8, 1.2, [m["Dark"], m["Hull"]], 51)
    export("jump_gate")


def asteroids():
    for k in range(3):
        reset(); m = mats()
        random.seed(100 + k)
        o = ico(1.0, (0, 0, 0), 1 if k < 2 else 2, m["Rock"])
        stretch = Vector((random.uniform(0.8, 1.4), random.uniform(0.7, 1.1), random.uniform(0.6, 1.0)))
        for v in o.data.vertices:
            v.co = Vector((v.co.x * stretch.x, v.co.y * stretch.y, v.co.z * stretch.z)) * random.uniform(0.78, 1.18)
        export(f"asteroid_{k}")


def planet():
    reset(); m = mats()
    ico(1.0, (0, 0, 0), 3, m["Planet"])
    export("planet")
    reset(); m = mats()
    torus(1.8, 0.35, (0, 0, 0), 32, 3, m["Planet"])
    bpy.context.active_object.scale = (1, 1, 0.05)
    export("planet_ring")


if __name__ == "__main__":
    sparrow(); mule(); wasp(); lancer(); corsair()
    station(); pirate_den(); jump_gate(); asteroids(); planet()
    print("ALL MODELS EXPORTED")
