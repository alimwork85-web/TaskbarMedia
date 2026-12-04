# Renders TaskbarMedia's 3D art in one Blender process (Blender 5.3, EEVEE):
#   out/icon-layer.png    the app icon (same shapes and colors as the flat icon) seen from above, no drop shadow
#   out/cover-disc.png    the default cover for the "Disc" design: a neutral record label
#   out/cover-square.png  the default cover for the "Ribbon" design and the capsule
# Run: blender.exe -b --factory-startup -P assets/blender/render.py
# Then: python assets/blender/make_assets.py  (adds the icon's shadow, writes app.ico, app-icon.png and the covers)
import math, os, sys
import bpy, bmesh

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SIZE = int(argv[0]) if argv else 1024


def lin(rgb):
    return (*[(c / 255) / 12.92 if c / 255 <= 0.04045 else ((c / 255 + 0.055) / 1.055) ** 2.4 for c in rgb], 1.0)


def gradient(name, stops, rough, axis="Y", lo=-2.0, hi=2.0, spec=0.1):
    """Principled material whose color runs through sRGB stops [(t, rgb)] along the object's Y (or radius)."""
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    p = nt.nodes["Principled BSDF"]
    p.inputs["Roughness"].default_value = rough
    p.inputs["Specular IOR Level"].default_value = spec
    tc = nt.nodes.new("ShaderNodeTexCoord")
    if axis == "R":
        val = nt.nodes.new("ShaderNodeVectorMath")
        val.operation = "LENGTH"
        nt.links.new(tc.outputs["Object"], val.inputs[0])
        out = val.outputs["Value"]
    else:
        val = nt.nodes.new("ShaderNodeSeparateXYZ")
        nt.links.new(tc.outputs["Object"], val.inputs[0])
        out = val.outputs[axis]
    mr = nt.nodes.new("ShaderNodeMapRange")
    mr.inputs["From Min"].default_value, mr.inputs["From Max"].default_value = lo, hi
    nt.links.new(out, mr.inputs["Value"])
    ramp = nt.nodes.new("ShaderNodeValToRGB")
    els = ramp.color_ramp.elements
    # sRGB in-between stops, so the ramp (which blends in linear) follows the flat icon's sRGB gradient
    fine = []
    for (t0, c0), (t1, c1) in zip(stops, stops[1:]):
        for k in range(4):
            f = k / 4
            fine.append((t0 + (t1 - t0) * f, [a + (b - a) * f for a, b in zip(c0, c1)]))
    fine.append(stops[-1])
    els[0].position, els[0].color = fine[0][0], lin(fine[0][1])
    els[1].position, els[1].color = fine[-1][0], lin(fine[-1][1])
    for t, c in fine[1:-1]:
        e = els.new(t)
        e.color = lin(c)
    nt.links.new(mr.outputs["Result"], ramp.inputs["Fac"])
    nt.links.new(ramp.outputs["Color"], p.inputs["Base Color"])
    return m


def flat(name, rgb, rough, spec=0.1):
    return gradient(name, [(0, rgb), (1, rgb)], rough, spec=spec)


def solid(name, loops, z, depth, mat, bevel, segments=4):
    """Flat shape at height z (one outline, or an outer and inner circle for a ring), thickened downward."""
    bm = bmesh.new()
    if len(loops) == 1:
        pts = loops[0]
        area = sum(x0 * y1 - x1 * y0 for (x0, y0), (x1, y1) in zip(pts, pts[1:] + pts[:1]))
        if area < 0:
            pts = pts[::-1]
        bm.faces.new([bm.verts.new((x, y, z)) for x, y in pts])
    else:  # annulus: quads between two loops with the same number of points
        a = [bm.verts.new((x, y, z)) for x, y in loops[0]]
        b = [bm.verts.new((x, y, z)) for x, y in loops[1]]
        n = len(a)
        for i in range(n):
            bm.faces.new((a[i], a[(i + 1) % n], b[(i + 1) % n], b[i]))
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        for f in bm.faces:
            if f.normal.z < 0:
                f.normal_flip()
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    bpy.context.collection.objects.link(ob)
    ob.data.materials.append(mat)
    so = ob.modifiers.new("solid", "SOLIDIFY")
    so.thickness, so.offset = depth, -1
    if bevel:
        bev = ob.modifiers.new("bevel", "BEVEL")
        bev.width, bev.segments, bev.limit_method = bevel, segments, "ANGLE"
    return ob


def circle(r, n=192, cx=0.0, cy=0.0):
    return [(cx + r * math.cos(2 * math.pi * i / n), cy + r * math.sin(2 * math.pi * i / n)) for i in range(n)]


def arc(r, a0, a1, steps, cx=0.0, cy=0.0):
    return [(cx + r * math.cos(a0 + (a1 - a0) * i / steps), cy + r * math.sin(a0 + (a1 - a0) * i / steps))
            for i in range(steps + 1)]


def rounded_square(half, corner):
    c, pts = half - corner, []
    for cx, cy, a in ((c, c, 0), (-c, c, 90), (-c, -c, 180), (c, -c, 270)):
        pts += arc(corner, math.radians(a), math.radians(a + 90), 16, cx, cy)
    return pts


def ring_arc(r, w, a0, a1, steps=160):
    """A band of width w along radius r from angle a0 to a1, with round caps (like the progress ring)."""
    ro, ri, h = r + w / 2, r - w / 2, w / 2
    pts = arc(ro, a0, a1, steps)
    pts += arc(h, a1, a1 - math.pi, 24, r * math.cos(a1), r * math.sin(a1))[1:-1] if a1 < a0 else \
        arc(h, a1, a1 + math.pi, 24, r * math.cos(a1), r * math.sin(a1))[1:-1]
    pts += arc(ri, a1, a0, steps)
    pts += arc(h, a0 + math.pi, a0, 24, r * math.cos(a0), r * math.sin(a0))[1:-1] if a1 < a0 else \
        arc(h, a0 - math.pi, a0 - 2 * math.pi, 24, r * math.cos(a0), r * math.sin(a0))[1:-1]
    return pts


def setup(world_strength, sun_energy):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("cam")
    cam_data.type, cam_data.ortho_scale = "ORTHO", 4.0
    cam = bpy.data.objects.new("cam", cam_data)
    cam.location = (0, 0, 10)
    scene.collection.objects.link(cam)
    scene.camera = cam
    sun = bpy.data.lights.new("sun", "SUN")
    sun.energy, sun.angle = sun_energy, math.radians(10)
    sun_ob = bpy.data.objects.new("sun", sun)
    sun_ob.rotation_euler = (math.radians(32), 0, math.radians(-140))  # from the upper left
    scene.collection.objects.link(sun_ob)
    world = bpy.data.worlds.new("world")
    world.use_nodes = True
    bg = world.node_tree.nodes["Background"]
    bg.inputs["Color"].default_value = (1, 1, 1, 1)
    bg.inputs["Strength"].default_value = world_strength
    scene.world = world
    engines = bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items.keys()
    scene.render.engine = next(e for e in engines if "EEVEE" in e)
    r = scene.render
    r.resolution_x = r.resolution_y = SIZE
    r.film_transparent = True
    r.image_settings.file_format = "PNG"
    r.image_settings.color_mode = "RGBA"
    scene.view_settings.view_transform = "Standard"
    return scene


def render(scene, name):
    scene.render.filepath = os.path.join(OUT, name)
    bpy.ops.render.render(write_still=True)
    print("RENDERED", scene.render.engine, scene.render.filepath)


# ---- App icon: the flat icon's numbers, in its 256-pixel grid (center 128, y down); 64 px = 1 unit ----
U = 1 / 64
PINK_TOP, PINK_BOTTOM = (236, 72, 120), (150, 28, 92)  # plate, top to bottom (10..246)
DISC_TOP, DISC_BOTTOM = (255, 214, 226), (254, 158, 189)  # record, top to bottom (68..188)
TRACK_ALPHA = 0.28  # the unplayed part of the ring: white over the plate
RING_R, RING_W, ARC = 87 * U, 19 * U, math.radians(252)  # ring from 12 o'clock, clockwise, 70%
DISC_R, HOLE_R = 60 * U, 18 * U

scene = setup(0.72, 0.85)
plate_y = (118 * U, -118 * U)
solid("plate", [rounded_square(118 * U, 52 * U)], 0.0, 0.3, gradient(
    "plate", [(0, PINK_BOTTOM), (1, PINK_TOP)], 0.45, lo=plate_y[1], hi=plate_y[0]), 0.07, 6)
track = [(0, [b + (255 - b) * TRACK_ALPHA for b in PINK_BOTTOM]), (1, [t + (255 - t) * TRACK_ALPHA for t in PINK_TOP])]
solid("track", [circle(RING_R + RING_W / 2), circle(RING_R - RING_W / 2)], 0.025, 0.05,
      gradient("track", track, 0.5, lo=plate_y[1], hi=plate_y[0]), 0.012, 3)
solid("ring", [ring_arc(RING_R, RING_W, math.pi / 2, math.pi / 2 - ARC)], 0.11, 0.14,
      flat("white", (255, 255, 255), 0.35), 0.06, 6)
solid("disc", [circle(DISC_R), circle(HOLE_R, 192)], 0.12, 0.17,
      gradient("disc", [(0, DISC_BOTTOM), (1, DISC_TOP)], 0.4, lo=-DISC_R, hi=DISC_R), 0.04, 5)
render(scene, "icon-layer.png")


# ---- Default covers: neutral greys, so they sit on any island color; an eighth note marks the art ----
def note(name, cx, cy, s, z, depth, mat, bevel):
    """An eighth note (head, stem, flag) of height about 1.5 * s, head centered at (cx, cy)."""
    rot = math.radians(-22)
    head = [(cx + s * (0.36 * math.cos(t) * math.cos(rot) - 0.25 * math.sin(t) * math.sin(rot)),
             cy + s * (0.36 * math.cos(t) * math.sin(rot) + 0.25 * math.sin(t) * math.cos(rot)))
            for t in (2 * math.pi * i / 96 for i in range(96))]
    x0, x1, top = cx + s * 0.22, cx + s * 0.35, cy + s * 1.25
    stem = [(x0, cy + s * 0.05), (x1, cy + s * 0.05), (x1, top), (x0, top)]
    flag = [(x1 - 0.01 * s, top)]
    for i in range(1, 25):  # outer edge sweeps right and down
        t = i / 24
        flag.append((x1 + s * (0.42 * math.sin(t * math.pi * 0.85)), top - s * 0.78 * t))
    for i in range(24, -1, -1):  # inner edge comes back up to the stem
        t = i / 24
        flag.append((x1 + s * (0.30 * math.sin(t * math.pi * 0.85)) - 0.01 * s, top - s * 0.22 - s * 0.5 * t))
    obs = [solid(name + p, [pts], z, depth, mat, 0) for p, pts in (("-head", head), ("-stem", stem), ("-flag", flag))]
    for ob in obs[1:]:
        bo = obs[0].modifiers.new("union", "BOOLEAN")
        bo.operation, bo.object = "UNION", ob
        ob.hide_render = True
    bev = obs[0].modifiers.new("bevel", "BEVEL")
    bev.width, bev.segments, bev.limit_method = bevel, 5, "ANGLE"
    return obs[0]


GREY_RIM, GREY_MID, GREY_LABEL, NOTE = (98, 102, 110), (132, 136, 144), (172, 176, 183), (234, 235, 238)

# Disc: the whole frame is the record face (radius 2); the app paints it in a circle and cuts its own hole.
scene = setup(0.62, 0.75)
solid("vinyl", [rounded_square(2.0, 0.01)], 0.0, 0.2,
      gradient("vinyl", [(0, GREY_MID), (0.55, GREY_MID), (1, GREY_RIM)], 0.5, axis="R", lo=0.0, hi=2.0), 0)
grooves = flat("groove", (118, 122, 130), 0.4, spec=0.3)
for r in (1.86, 1.72, 1.58, 1.44):  # fine raised grooves catch the light as the record turns
    solid("groove%.2f" % r, [circle(r + 0.012), circle(r - 0.012)], 0.012, 0.02, grooves, 0.006, 2)
solid("label", [circle(1.25), circle(0.5)], 0.03, 0.05,
      gradient("label", [(0, GREY_LABEL), (1, (150, 154, 162))], 0.45, axis="R", lo=0.5, hi=1.25), 0.03, 4)
a = math.radians(40)  # off center, so the spin shows
note("note", 1.0 * math.cos(a) - 0.16, 1.0 * math.sin(a) - 0.42, 0.62, 0.11, 0.08, flat("note", NOTE, 0.35), 0.025)
render(scene, "cover-disc.png")

# Square: a soft grey tile with the note in the middle (the Ribbon design crops the sides, so keep it narrow).
scene = setup(0.62, 0.75)
solid("tile", [rounded_square(2.0, 0.01)], 0.0, 0.2,
      gradient("tile", [(0, (92, 96, 104)), (1, (146, 150, 158))], 0.5, lo=-2.0, hi=2.0), 0)
solid("halo", [circle(1.35), circle(1.2)], 0.015, 0.03, flat("halo", (128, 132, 140), 0.45), 0.012, 3)
note("note", -0.2, -0.72, 1.1, 0.22, 0.16, flat("note", NOTE, 0.35), 0.05)
render(scene, "cover-square.png")
