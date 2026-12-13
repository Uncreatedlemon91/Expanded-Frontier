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


def sparrow():
    reset(); m = mats()
    box((3.2, 0.9, 0.7), (0.1, 0, 0), m["Hull"], taper=(0.35, 0.45))            # fuselage
    cone(0.36, 0.0, 1.2, (2.3, 0, 0), "X", 6, m["Hull"])                         # nose
    box((1.1, 0.5, 0.35), (0.6, 0, 0.45), m["Dark"], taper=(0.6, 0.4))           # canopy
    mirror_pair(lambda s: wing(1.8, 1.5, 0.12, (-0.2, s * 0.4, -0.05), 0.9, m["Hull"], s))
    mirror_pair(lambda s: box((1.0, 0.12, 0.16), (-0.7, s * 1.5, 0.0), m["Accent"]))   # wing stripes
    mirror_pair(lambda s: box((1.1, 0.14, 0.14), (0.4, s * 2.0, -0.02), m["Dark"]))    # wingtip guns
    box((0.9, 0.08, 0.7), (-1.1, 0, 0.55), m["Accent"], taper=(1, 0.4))           # tail fin
    cyl(0.32, 0.6, (-1.6, 0, 0), "X", 8, m["Dark"])                               # engine
    cyl(0.24, 0.1, (-1.92, 0, 0), "X", 8, m["Glow"])
    export("sparrow")


def mule():
    reset(); m = mats()
    box((2.0, 1.6, 1.3), (2.4, 0, 0.1), m["Hull"], taper=(0.7, 0.7))             # cab
    box((0.7, 1.2, 0.5), (3.2, 0, 0.45), m["Dark"], taper=(0.7, 0.5))            # windows
    box((5.2, 0.5, 0.5), (-0.6, 0, 0), m["Dark"])                                 # spine
    for i, x in enumerate((0.9, -0.7, -2.3)):                                      # cargo containers
        mirror_pair(lambda s, x=x, i=i: box((1.4, 1.1, 1.1), (x, s * 0.85, 0), m["Accent"] if i == 1 else m["Hull"]))
    mirror_pair(lambda s: cyl(0.45, 1.1, (-3.5, s * 0.9, 0), "X", 8, m["Dark"]))
    mirror_pair(lambda s: cyl(0.34, 0.1, (-4.06, s * 0.9, 0), "X", 8, m["Glow"]))
    cyl(0.35, 0.3, (0.9, 0, 0.75), "Z", 6, m["Dark"])                              # turret base
    box((0.8, 0.12, 0.12), (1.3, 0, 0.9), m["Dark"])
    export("mule")


def wasp():
    reset(); m = mats()
    box((3.0, 0.8, 0.6), (0.3, 0, 0), m["Dark"], taper=(0.25, 0.4))
    cone(0.3, 0.0, 1.4, (2.5, 0, 0), "X", 4, m["Accent"])
    box((0.9, 0.45, 0.3), (0.5, 0, 0.38), m["Glow"], taper=(0.5, 0.5))           # red-lit canopy recoloured in game
    # Forward-swept blades.
    for s in (1, -1):
        o = box((1.2, 2.0, 0.1), (-0.3, s * 1.2, 0), m["Hull"])
        for v in o.data.vertices:
            if v.co.y * s > 0:
                v.co.x += 1.2
        box((1.6, 0.1, 0.12), (0.7, s * 2.15, 0), m["Accent"])
        box((0.9, 0.1, 0.5), (-0.9, s * 0.55, 0.3), m["Accent"], taper=(1, 0.3))
    mirror_pair(lambda s: cyl(0.25, 0.7, (-1.4, s * 0.35, 0), "X", 6, m["Dark"]))
    mirror_pair(lambda s: cyl(0.18, 0.1, (-1.78, s * 0.35, 0), "X", 6, m["Glow"]))
    export("wasp")


def lancer():
    reset(); m = mats()
    box((4.6, 1.2, 0.8), (0.2, 0, 0), m["Hull"], taper=(0.4, 0.6))
    cone(0.4, 0.0, 1.0, (3.0, 0, 0), "X", 6, m["Hull"])
    box((4.0, 0.25, 0.25), (1.5, 0, 0.5), m["Dark"])                              # heavy barrel
    box((1.2, 0.6, 0.35), (0.3, 0, 0.55), m["Dark"], taper=(0.7, 0.6))
    for s in (1, -1):
        box((2.6, 0.7, 0.6), (-0.5, s * 1.35, -0.1), m["Hull"], taper=(0.6, 0.7))  # side pods
        box((2.2, 0.15, 0.2), (-0.5, s * 1.72, -0.1), m["Accent"])
        box((0.9, 0.9, 0.12), (-0.6, s * 0.8, -0.1), m["Hull"])
        cyl(0.32, 0.5, (-2.0, s * 1.35, -0.1), "X", 8, m["Dark"])
        cyl(0.25, 0.1, (-2.28, s * 1.35, -0.1), "X", 8, m["Glow"])
    cyl(0.3, 0.3, (-0.8, 0, 0.5), "Z", 6, m["Dark"])
    box((0.7, 0.1, 0.1), (-0.4, 0, 0.62), m["Dark"])
    box((1.0, 0.1, 0.8), (-1.6, 0, 0.6), m["Accent"], taper=(1, 0.4))
    export("lancer")


def corsair():
    reset(); m = mats()
    box((6.0, 2.0, 1.0), (0, 0, 0), m["Hull"], taper=(0.35, 0.6))
    box((4.0, 1.4, 0.7), (-0.4, 0, 0.75), m["Hull"], taper=(0.5, 0.6))
    box((1.2, 0.8, 0.4), (0.9, 0, 1.2), m["Dark"], taper=(0.6, 0.5))             # bridge
    cone(0.55, 0.0, 1.4, (3.6, 0, 0), "X", 6, m["Hull"])
    for s in (1, -1):
        box((3.4, 0.3, 0.3), (1.6, s * 0.75, -0.2), m["Dark"])                    # twin heavy guns
        box((4.5, 0.2, 0.25), (-0.4, s * 1.05, 0.25), m["Accent"])
        o = box((2.0, 1.6, 0.18), (-1.3, s * 1.7, -0.2), m["Hull"])
        for v in o.data.vertices:
            if v.co.y * s > 0:
                v.co.x -= 0.6
        cyl(0.3, 0.3, (-0.6, s * 1.9, 0.0), "Z", 6, m["Dark"])                    # wing turrets
        cyl(0.45, 0.8, (-3.2, s * 0.6, 0), "X", 8, m["Dark"])
        cyl(0.36, 0.1, (-3.62, s * 0.6, 0), "X", 8, m["Glow"])
    export("corsair")


# ----------------------------------------------------------------------------- world objects


def station():
    reset(); m = mats()
    cyl(3.2, 4.0, (0, 0, 0), "Z", 10, m["Hull"])                                   # hub
    cone(3.2, 1.4, 1.6, (0, 0, 2.8), "Z", 10, m["Hull"])
    cone(3.2, 1.4, 1.6, (0, 0, -2.8), "Z", 10, m["Hull"])
    cyl(1.0, 2.4, (0, 0, 4.6), "Z", 6, m["Dark"])                                  # antenna mast
    ico(0.6, (0, 0, 6.0), 1, m["Glow"])
    torus(9.0, 0.9, (0, 0, 0), 20, 6, m["Hull"])                                   # habitat ring
    torus(9.0, 0.95, (0, 0, 0), 20, 4, m["Accent"], rot=(0, 0, math.pi / 20))
    for i in range(4):                                                             # spokes
        a = i * math.pi / 2 + math.pi / 4
        box((6.0, 0.5, 0.5), (math.cos(a) * 5.6, math.sin(a) * 5.6, 0), m["Dark"], rot=(0, 0, a))
    for i in range(3):                                                             # docking arms
        a = i * 2 * math.pi / 3
        box((4.0, 0.8, 0.8), (math.cos(a) * 4.5, math.sin(a) * 4.5, -1.6), m["Hull"], rot=(0, 0, a))
        cyl(0.7, 0.4, (math.cos(a) * 6.6, math.sin(a) * 6.6, -1.6), "Z", 6, m["Glow"])
    for s in (1, -1):                                                              # solar panels
        box((0.3, 7.0, 3.0), (0, s * 14.0, 0), m["Panel"])
        box((0.3, 3.0, 0.3), (0, s * 10.0, 0), m["Dark"])
    export("station")


def pirate_den():
    reset(); m = mats()
    random.seed(7)
    rock = ico(6.5, (0, 0, 0), 2, m["Rock"])
    for v in rock.data.vertices:
        v.co *= random.uniform(0.75, 1.2)
    for i in range(5):
        a = i * 2 * math.pi / 5 + 0.3
        box((2.5, 2.0, 1.6), (math.cos(a) * 6.0, math.sin(a) * 6.0, random.uniform(-1, 2)), m["Hull"] if i % 2 else m["Dark"], rot=(0, 0, a))
    for i in range(3):
        a = i * 2 * math.pi / 3
        box((5.0, 0.7, 0.7), (math.cos(a) * 8.5, math.sin(a) * 8.5, 0), m["Dark"], rot=(0, 0, a))
        cyl(0.6, 0.4, (math.cos(a) * 11.0, math.sin(a) * 11.0, 0), "Z", 6, m["Accent"])
    cyl(0.5, 5.0, (1.5, 1.0, 6.0), "Z", 6, m["Dark"])
    ico(0.7, (1.5, 1.0, 8.6), 1, m["Accent"])
    export("pirate_den")


def jump_gate():
    reset(); m = mats()
    # Ring stands upright; the game rotates it so ships fly through toward the target system.
    torus(8.0, 1.0, (0, 0, 0), 12, 4, m["Hull"], rot=(0, math.pi / 2, 0))
    torus(7.0, 0.35, (0, 0, 0), 24, 4, m["Glow"], rot=(0, math.pi / 2, 0))
    for i in range(6):
        a = i * math.pi / 3
        box((1.6, 1.4, 2.4), (0, math.cos(a) * 8.6, math.sin(a) * 8.6), m["Accent"] if i % 2 else m["Dark"], rot=(a, 0, 0))
    box((2.0, 2.0, 8.0), (0, 0, -12.0), m["Dark"])                                 # pylon
    box((4.0, 4.0, 1.0), (0, 0, -16.0), m["Hull"])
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
