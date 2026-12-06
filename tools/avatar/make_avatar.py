"""
Builds the astronaut that stands in for other players, and packs it into assets/Avatar.bin.

    blender -b --factory-startup --python-exit-code 1 --python tools/avatar/make_avatar.py -- --out assets/Avatar.bin
    ... -- --out assets/Avatar.bin --preview some/folder      (also renders some/folder/avatar.png)

Everything is generated here from spheres, tubes and rounded boxes: no model file is read, so the figure is
this repository's own work and can be rebuilt by anyone. Written for Blender 5.3; Blender is only used to
work out smooth normals and to render the preview.

Rail contract
  Space     Modelled in metres with the origin at the player's eyes, +X = their right, +Y = where they look,
            +Z = up. Written out as Unity's avatar space (x, z, y), with every triangle reversed because that
            swap mirrors the figure.
  Slots     Exactly the six material slots AvatarModel colours: visor, ring, suit, accent, cuffs, hoses.
  Limits    More than 65535 vertices, more than 200000 triangles in a slot, an empty slot, a triangle facing
            away from its normals or a figure that is inside out stops the script with an error before
            anything is written. Zero-area triangles are dropped. The file is replaced in one step once
            those checks have passed; the optional preview is rendered after that.
  Joints    Nine bones (BONE_NAMES): the body, and an upper and a lower bone for each arm and leg. Every point
            follows one or two of them. A limb's skin and the ribbed cover of its joint bend with the joint;
            every other part is stiff and moves the way its middle does (the knee pad, which sits on the
            joint, goes halfway). The tool and the muzzle follow the right forearm. A point that two parts
            share while following different bones stops the script before anything is written.
  Output    The packed format AvatarData.Decode reads, version 2: "SCA1", the unpacked length, then the
            deflated mesh scrambled with the decoder's keystream. The mesh is what version 1 was (positions
            as floats, normals as signed bytes, 16-bit indices per slot, the muzzle point) followed by the
            bones (parent, head, tail), two bones and the first one's share for every point, and the
            muzzle's bone.
"""
import bisect
import math
import os
import struct
import sys
import zlib

import bpy
from mathutils import Matrix, Vector

V = Vector
X, Y, Z = V((1, 0, 0)), V((0, 1, 0)), V((0, 0, 1))
VISOR, RING, SUIT, ACCENT, CUFFS, HOSES = range(6)
SLOT_NAMES = ("visor", "ring", "suit", "accent", "cuffs", "hoses")
# Colour, metallic, smoothness: AvatarModel.kLooks. Only the preview uses them; accent is the player's colour.
LOOKS = (
    ((0.05, 0.07, 0.11), 0.5, 0.92),
    ((0.60, 0.62, 0.66), 0.85, 0.65),
    ((0.86, 0.86, 0.84), 0.0, 0.35),
    ((1.0, 0.55, 0.1), 0.1, 0.45),
    ((0.18, 0.18, 0.20), 0.3, 0.40),
    ((0.30, 0.30, 0.32), 0.1, 0.30),
)
MAX_VERTICES = 65535
# Bones, in the order FigureRig (src/Players) knows them by. A lower bone hangs on its upper bone, an upper bone on the body.
BODY, THIGH_R, SHIN_R, THIGH_L, SHIN_L, UPPER_ARM_R, FOREARM_R, UPPER_ARM_L, FOREARM_L = range(9)
BONE_NAMES = ("body", "thigh.R", "shin.R", "thigh.L", "shin.L", "upperarm.R", "forearm.R", "upperarm.L", "forearm.L")
rad = math.radians


# ------------------------------------------------------------------------------------------------ geometry

def spow(c, e):
    """Signed power: the superellipse building block."""
    return math.copysign(abs(c) ** e, c)


def perp(w, hint=None):
    """A unit vector at right angles to w, as close to hint as possible."""
    h = hint if hint is not None else (X if abs(w.dot(X)) < 0.9 else Y)
    u = h - w * h.dot(w)
    if u.length < 1e-6:
        h = Y if abs(w.dot(Y)) < 0.9 else Z
        u = h - w * h.dot(w)
    return u.normalized()


def columns(a, b, c):
    """The rotation whose local x, y, z axes are a, b, c."""
    return Matrix((a, b, c)).transposed()


def ring(c, u, v, ru, rv, n):
    return [c + u * (ru * math.cos(2 * math.pi * i / n)) + v * (rv * math.sin(2 * math.pi * i / n)) for i in range(n)]


def loft(sections):
    """Quads between consecutive sections. A section is a closed ring of points, or one point (a pole)."""
    verts, index, faces = [], [], []
    for s in sections:
        if isinstance(s, Vector):
            index.append([len(verts)])
            verts.append(s)
        else:
            index.append(list(range(len(verts), len(verts) + len(s))))
            verts.extend(s)
    for a, b in zip(index, index[1:]):
        n = max(len(a), len(b))
        if n == 1:
            continue
        for k in range(n):
            k2 = (k + 1) % n
            faces.append((a[k % len(a)], a[k2 % len(a)], b[k2 % len(b)], b[k % len(b)]))
    return verts, faces


def face_normal(verts, f):
    n = V((0, 0, 0))
    for i in range(1, len(f) - 1):
        n += (verts[f[i]] - verts[f[0]]).cross(verts[f[i + 1]] - verts[f[0]])
    return n


class SEll:
    """A superellipsoid (a sphere at exponents 1, a rounded box towards 0), and points on its surface."""

    def __init__(self, c, r, e1=1.0, e2=1.0, rot=None):
        self.c, self.r, self.e1, self.e2 = V(c), r, e1, e2
        self.rot = rot or Matrix.Identity(3)
        self.inv = self.rot.transposed()

    def point(self, lon, lat):
        cl = spow(math.cos(lat), self.e1)
        return self.c + self.rot @ V((self.r[0] * cl * spow(math.cos(lon), self.e2),
                                      self.r[1] * cl * spow(math.sin(lon), self.e2),
                                      self.r[2] * spow(math.sin(lat), self.e1)))

    def sections(self, nu, nv):
        secs = [self.point(0, -math.pi / 2)]
        for j in range(1, nv):
            lat = -math.pi / 2 + math.pi * j / nv
            secs.append([self.point(2 * math.pi * i / nu, lat) for i in range(nu)])
        secs.append(self.point(0, math.pi / 2))
        return secs

    def onto(self, p, lift=0.0):
        """Where the ray from the centre through p leaves the surface, moved lift metres further out."""
        d = V(p) - self.c
        q = self.inv @ d
        a = (abs(q.x / self.r[0]) ** (2 / self.e2) + abs(q.y / self.r[1]) ** (2 / self.e2)) ** (self.e2 / self.e1)
        f = a + abs(q.z / self.r[2]) ** (2 / self.e1)
        return self.c + d * f ** (-self.e1 / 2) + d.normalized() * lift


class Path:
    """A smooth curve through control points with a radius (or two, for an oval) at each. x counts control points."""
    RES = 16

    def __init__(self, pts, radii, hint=X):
        p = [V(q) for q in pts]
        k = self.K = len(p)
        self.radii = [(r, r) if isinstance(r, (int, float)) else tuple(r) for r in radii]
        # Centripetal Catmull-Rom: unlike the uniform kind it cannot loop back where control points sit close together.
        p = [p[0] * 2 - p[1]] + p + [p[-1] * 2 - p[-2]]
        knots = [0.0]
        for a, b in zip(p, p[1:]):
            knots.append(knots[-1] + max((b - a).length, 1e-6) ** 0.5)
        self.c = [self._point(p, knots, i, j / self.RES) for i in range(k - 1) for j in range(self.RES)]
        self.c.append(self._point(p, knots, k - 2, 1.0))
        self.s = [0.0]
        for a, b in zip(self.c, self.c[1:]):
            self.s.append(self.s[-1] + (b - a).length)
        last = len(self.c) - 1
        self.t = [(self.c[min(i + 1, last)] - self.c[max(i - 1, 0)]).normalized() for i in range(last + 1)]
        self.u = [perp(self.t[0], hint)]
        for t in self.t[1:]:
            self.u.append(perp(t, self.u[-1]))  # carried along the curve, so the tube does not twist

    @staticmethod
    def _point(p, knots, i, f):
        """The curve between control points i and i + 1 (p and knots carry one extra point at each end)."""
        p0, p1, p2, p3 = p[i:i + 4]
        t0, t1, t2, t3 = knots[i:i + 4]
        t = t1 + (t2 - t1) * f
        a1 = p0 * ((t1 - t) / (t1 - t0)) + p1 * ((t - t0) / (t1 - t0))
        a2 = p1 * ((t2 - t) / (t2 - t1)) + p2 * ((t - t1) / (t2 - t1))
        a3 = p2 * ((t3 - t) / (t3 - t2)) + p3 * ((t - t2) / (t3 - t2))
        b1 = a1 * ((t2 - t) / (t2 - t0)) + a2 * ((t - t0) / (t2 - t0))
        b2 = a2 * ((t3 - t) / (t3 - t1)) + a3 * ((t - t1) / (t3 - t1))
        return b1 * ((t2 - t) / (t2 - t1)) + b2 * ((t - t1) / (t2 - t1))

    def _split(self, x):
        f = min(max(x, 0.0), self.K - 1) * self.RES
        i = min(int(f), len(self.c) - 2)
        return i, f - i

    def at(self, x):
        i, a = self._split(x)
        t = self.t[i].lerp(self.t[i + 1], a).normalized()
        u = perp(t, self.u[i].lerp(self.u[i + 1], a))
        seg = min(int(min(max(x, 0.0), self.K - 1)), self.K - 2)
        b = min(max(x - seg, 0.0), 1.0)
        b = b * b * (3 - 2 * b)
        r0, r1 = self.radii[seg], self.radii[seg + 1]
        return self.c[i].lerp(self.c[i + 1], a), t, u, t.cross(u), r0[0] + (r1[0] - r0[0]) * b, r0[1] + (r1[1] - r0[1]) * b

    def arc(self, x):
        i, a = self._split(x)
        return self.s[i] + (self.s[i + 1] - self.s[i]) * a

    def x_at(self, arc):
        """The inverse of arc: where along the path that many metres have passed."""
        i = min(max(bisect.bisect_right(self.s, arc) - 1, 0), len(self.s) - 2)
        return (i + (arc - self.s[i]) / max(self.s[i + 1] - self.s[i], 1e-9)) / self.RES


class Model:
    """Collects closed parts: welded points, faces turned outward, one material slot and one crease angle each."""

    def __init__(self):
        self.parts = []

    def add(self, name, verts, faces, slot, sharp=40.0, out_from=None, mirror=False):
        index, remap, pts = {}, [], []
        for v in verts:
            key = (round(v.x, 6), round(v.y, 6), round(v.z, 6))
            if key not in index:
                index[key] = len(pts)
                pts.append(V(v))
            remap.append(index[key])
        fs = []
        for f in faces:
            g = []
            for i in f:
                if remap[i] not in g:
                    g.append(remap[i])
            if len(g) >= 3:
                fs.append(tuple(g))
        # Outward means: away from out_from for an open panel, a positive volume for a closed part.
        centre = out_from if out_from is not None else sum(pts, V((0, 0, 0))) / len(pts)
        if sum(face_normal(pts, f).dot(pts[f[0]] - centre) for f in fs) < 0:
            fs = [tuple(reversed(f)) for f in fs]
        self.parts.append((name, pts, fs, slot, sharp))
        if mirror:
            flipped = None if out_from is None else V((-out_from.x, out_from.y, out_from.z))
            self.add(name + ".L", [V((-v.x, v.y, v.z)) for v in pts], fs, slot, sharp, flipped)

    def sell(self, name, s, slot, nu=32, nv=16, sharp=40.0, mirror=False):
        self.add(name, *loft(s.sections(nu, nv)), slot, sharp, mirror=mirror)

    def lathe(self, name, base, axis, profile, slot, n=20, sharp=33.0, hint=None, mirror=False):
        """Rings of radius r at height h along axis for each (h, r); radius 0 is a point, open ends get a flat cap."""
        base, w = V(base), V(axis).normalized()
        u = perp(w, hint)
        v = w.cross(u)
        secs = [base + w * profile[0][0]] if profile[0][1] > 1e-6 else []
        secs += [base + w * h if r <= 1e-6 else ring(base + w * h, u, v, r, r, n) for h, r in profile]
        if profile[-1][1] > 1e-6:
            secs.append(base + w * profile[-1][0])
        self.add(name, *loft(secs), slot, sharp, mirror=mirror)

    def tube(self, name, path, slot, x0=0.0, x1=None, grow=0.0, n=16, seg=0.028, caps=("round", "round"), ripple=None,
             dome=0.7, sharp=40.0, mirror=False):
        """Part of a path as a tube: grow widens it, ripple(metres along it) adds ribs, caps close the ends."""
        x1 = path.K - 1 if x1 is None else x1
        s0, s1 = path.arc(x0), path.arc(x1)
        count = max(2, int(math.ceil((s1 - s0) / seg)))
        secs = []
        for j in range(count + 1):
            along = (s1 - s0) * j / count
            c, t, u, v, ru, rv = path.at(path.x_at(s0 + along))
            g = grow + (ripple(along) if ripple else 0.0)
            secs.append(ring(c, u, v, ru + g, rv + g, n))
        for end, x, sign in ((0, x0, -1.0), (1, x1, 1.0)):
            c, t, u, v, ru, rv = path.at(x)
            ru, rv = ru + grow, rv + grow
            h = dome * min(ru, rv)
            cap = []
            if caps[end] == "round":
                cap = [ring(c + t * (sign * h * math.sin(a)), u, v, ru * math.cos(a), rv * math.cos(a), n) for a in (rad(30), rad(60))]
                cap.append(c + t * (sign * h))
            else:
                cap.append(c)
            secs = list(reversed(cap)) + secs if end == 0 else secs + cap
        self.add(name, *loft(secs), slot, sharp, mirror=mirror)

    def torus(self, name, c, axis, ru, rv, r, slot, nu=20, nv=8, hint=None, sharp=60.0, mirror=False):
        c, w = V(c), V(axis).normalized()
        u = perp(w, hint)
        v = w.cross(u)
        secs = []
        for i in range(nu + 1):
            a = 2 * math.pi * (i % nu) / nu
            e = c + u * (ru * math.cos(a)) + v * (rv * math.sin(a))
            out = (u * (math.cos(a) / ru) + v * (math.sin(a) / rv)).normalized()
            secs.append([e + out * (r * math.cos(2 * math.pi * j / nv)) + w * (r * math.sin(2 * math.pi * j / nv)) for j in range(nv)])
        self.add(name, *loft(secs), slot, sharp, mirror=mirror)

    def rbox(self, name, c, half, r, slot, rot=None, k=2, sharp=35.0, mirror=False):
        """A box with rounded edges: half sizes along its own x, y, z, edge radius r."""
        c, rot = V(c), rot or Matrix.Identity(3)
        rr = [min(r, h) for h in half]
        inner = [h - q for h, q in zip(half, rr)]
        coords = []
        for i in range(3):
            pos = [inner[i] + rr[i] * math.tan(rad(45.0 * j / k)) for j in range(k + 1)]
            coords.append([-x for x in reversed(pos)] + (pos if inner[i] > 1e-6 else pos[1:]))

        def place(p):
            q = [min(max(p[i], -inner[i]), inner[i]) for i in range(3)]
            e = V([(p[i] - q[i]) / rr[i] for i in range(3)])
            if e.length > 1e-9:
                e.normalize()
            return c + rot @ V([q[i] + e[i] * rr[i] for i in range(3)])

        verts, faces = [], []
        for a in range(3):
            b, d = (a + 1) % 3, (a + 2) % 3
            for sign in (1.0, -1.0):
                base, nb, nd = len(verts), len(coords[b]), len(coords[d])
                for i in range(nb):
                    for j in range(nd):
                        p = [0.0, 0.0, 0.0]
                        p[a], p[b], p[d] = sign * half[a], coords[b][i], coords[d][j]
                        verts.append(place(p))
                for i in range(nb - 1):
                    for j in range(nd - 1):
                        q = (base + i * nd + j, base + (i + 1) * nd + j, base + (i + 1) * nd + j + 1, base + i * nd + j + 1)
                        faces.append(q if sign > 0 else tuple(reversed(q)))
        self.add(name, verts, faces, slot, sharp, mirror=mirror)

    def panel(self, name, s, f, right, half_w, half_h, slot, exp=2.5, lift=0.004, edge=-0.003, bulge=0.0, nr=5, nt=48,
              sharp=50.0, mirror=False):
        """A raised panel on a superellipsoid: half_w is the angle along `right`, half_h the angle around it."""
        f = V(f).normalized()
        r = perp(f, V(right))
        up = f.cross(r)

        def point(sx, sy, out):
            az, el = half_w * sx, half_h * sy
            return s.onto(s.c + (f * math.cos(el) + up * math.sin(el)) * math.cos(az) + r * math.sin(az), out)

        def outline(scale, out):
            pts = []
            for i in range(nt):
                t = 2 * math.pi * i / nt
                pts.append(point(scale * spow(math.cos(t), 2 / exp), scale * spow(math.sin(t), 2 / exp), out))
            return pts

        secs = [point(0, 0, lift + bulge)]
        for j in range(1, nr + 1):
            secs.append(outline(0.93 * j / nr, lift + bulge * (1 - (j / nr) ** 2)))
        secs.append(outline(1.0, edge))
        self.add(name, *loft(secs), slot, sharp, out_from=s.c, mirror=mirror)

    def hand(self, name, wrist, fwd, back, handed, curls, slot=CUFFS):
        """A glove: fwd runs wrist to knuckles, back is the back of the hand, curls are the finger joint angles."""
        fwd = V(fwd).normalized()
        back = perp(fwd, V(back))
        side = back.cross(fwd) * handed  # towards the thumb
        self.rbox(name + ".palm", wrist + fwd * 0.058, (0.048, 0.056, 0.023), 0.021, slot, rot=columns(side, fwd, back))
        for i, s in enumerate((-0.036, -0.012, 0.012, 0.036)):
            p = wrist + fwd * 0.104 + side * s + back * 0.004
            pts, steps = [p], 9
            for j in range(steps):  # the curl grows evenly between the joints, so the finger bends in an arc
                d = (j + 0.5) / steps * 3
                a = curls[0] * d if d < 1 else curls[int(d) - 1] + (curls[min(int(d), 2)] - curls[int(d) - 1]) * (d - int(d))
                p = p + (fwd * math.cos(a) - back * math.sin(a)) * ((0.086 if i in (0, 3) else 0.094) / steps)
                pts.append(p)
            self.tube("%s.finger%d" % (name, i), Path(pts, [0.0135 - 0.0002 * j for j in range(steps + 1)], hint=side), slot, n=8, seg=0.012, dome=0.9)
        p0 = wrist + fwd * 0.03 + side * 0.044 - back * 0.004
        p1 = p0 + (fwd * 0.75 + side * 0.5 - back * 0.3).normalized() * 0.04
        p2 = p1 + (fwd * 0.8 - back * (0.3 + math.sin(curls[0])) - side * 0.1).normalized() * 0.032
        self.tube(name + ".thumb", Path((p0, p1, p2), (0.0155, 0.0145, 0.013), hint=back), slot, n=8, seg=0.012, dome=0.9)


def ribs(height, period):
    return lambda s: height * (0.5 - 0.5 * math.cos(2 * math.pi * s / period))


def jointed(points, radii, bend):
    """A path for a limb: straight between the joints, turning the corner within `bend` metres of each joint."""
    pts, rs = [V(points[0])], [radii[0]]
    for i in range(1, len(points) - 1):
        a, j, b = V(points[i - 1]), V(points[i]), V(points[i + 1])
        ta, tb = min(bend / (a - j).length, 0.45), min(bend / (b - j).length, 0.45)
        pts += [j.lerp(a, ta), j.lerp(b, tb)]
        rs += [radii[i] + (radii[i - 1] - radii[i]) * ta, radii[i] + (radii[i + 1] - radii[i]) * tb]
    pts.append(V(points[-1]))
    rs.append(radii[-1])
    return Path(pts, rs)  # for one joint: x = 0 start, 1 before the joint, 1.5 the joint, 2 after it, 3 end


# ------------------------------------------------------------------------------------------------ the joints

def follow(upper, lower, lower_share):
    """Two bones and the first one's share out of 255. A point that follows a single bone names it twice."""
    share = 255 - int(round(255 * max(0.0, min(1.0, lower_share))))
    return (upper, upper, 255) if share == 255 else (lower, lower, 255) if share == 0 else (upper, lower, share)


class Limb:
    """An upper and a lower bone with the joint between them, for the parts whose names start with `prefix`.

    The lower bone's share of a point goes smoothly from 0 to 1 across the plane that halves the corner at the
    joint, over the stretch where the limb's skin turns that corner (`bend` metres along each bone, see jointed).
    """

    def __init__(self, prefix, bones, top, joint, end, bend):
        self.prefix, (self.upper, self.lower) = prefix, bones
        self.top, self.joint, self.end = V(top), V(joint), V(end)
        along = (self.joint - self.top).normalized()
        self.across = (along + (self.end - self.joint).normalized()).normalized()
        self.reach = bend * along.dot(self.across)

    def owns(self, name):
        return name == self.prefix or name.startswith(self.prefix + ".")

    def bends(self, name):
        """The limb's skin and the ribbed cover of its joint bend; every other part of the limb is stiff."""
        return name in (self.prefix, self.prefix + ".knee", self.prefix + ".elbow")

    def at(self, p):
        x = max(0.0, min(1.0, 0.5 + (V(p) - self.joint).dot(self.across) / (2 * self.reach)))
        return follow(self.upper, self.lower, x * x * (3 - 2 * x))


def skin_rule(limbs, name, pts):
    """Which bones a part's points follow: a function from a point to (bone, bone, the first one's share of 255)."""
    fixed = follow(BODY, BODY, 0.0)
    if name.startswith("tool."):
        fixed = follow(FOREARM_R, FOREARM_R, 0.0)
    for limb in limbs:
        if limb.owns(name):
            if limb.bends(name):
                return limb.at
            fixed = limb.at(sum(pts, V((0, 0, 0))) / len(pts))  # stiff: all of it moves the way its middle does
    return lambda p: fixed


# ------------------------------------------------------------------------------------------------ the figure

def build():
    """The astronaut, floating with knees slightly bent and a hand tool in the right hand. Returns (model, muzzle, limbs)."""
    m = Model()
    limbs = []

    # Helmet: white shell, a wide dark visor in a metal frame, a stripe in the player's colour over the top.
    helmet = SEll((0, -0.035, 0.015), (0.185, 0.19, 0.185))
    m.sell("helmet", helmet, SUIT, nu=36, nv=18)
    look = V((0, 1, 0.05))
    m.panel("visor.frame", helmet, look, X, rad(67), rad(46), RING, exp=3.0, lift=0.005, edge=-0.004, nr=3, nt=48)
    m.panel("visor", helmet, look, X, rad(61), rad(40), VISOR, exp=3.0, lift=0.010, edge=0.002, bulge=0.012, nr=6, nt=48, sharp=60)
    m.panel("helmet.stripe", helmet, V((0, -0.3, 1)), X, rad(19), rad(50), ACCENT, exp=5.0, lift=0.005, edge=-0.003, nr=3, nt=40)
    m.lathe("helmet.ear", (0.175, -0.035, 0.0), X, ((0, 0.06), (0.022, 0.06), (0.032, 0.05)), RING, n=20, mirror=True)
    m.lathe("helmet.ear.cap", (0.207, -0.035, 0.0), X, ((0, 0.037), (0.007, 0.033)), ACCENT, n=20, mirror=True)
    lamp = helmet.onto(helmet.c + V((0.62, 0.52, 0.6)), -0.012)
    m.lathe("helmet.lamp", lamp, Y, ((0, 0.03), (0.05, 0.03), (0.056, 0.025)), RING, n=16, mirror=True)
    m.lathe("helmet.lamp.lens", lamp + Y * 0.056, Y, ((0, 0.022), (0.004, 0.018)), SUIT, n=16, mirror=True)
    m.lathe("neck.ring", (0, -0.035, -0.232), Z, ((0, 0.142), (0.02, 0.148), (0.042, 0.142), (0.06, 0.124), (0.072, 0.116)), RING, n=32)

    # Torso: hard upper part, a waist ring, soft lower part.
    hut = SEll((0, -0.035, -0.41), (0.238, 0.17, 0.24), 0.72, 0.72)
    m.sell("torso", hut, SUIT, nu=36, nv=16)
    m.tube("abdomen", Path(((0, -0.035, -0.55), (0, -0.035, -0.69), (0, -0.03, -0.83)), ((0.2, 0.148), (0.188, 0.142), (0.2, 0.15)), hint=X),
           SUIT, n=28, caps=("flat", "flat"))
    m.torus("waist.ring", (0, -0.035, -0.6), Z, 0.204, 0.153, 0.017, RING, nu=36)
    m.sell("hips", SEll((0, -0.03, -0.83), (0.212, 0.156, 0.135), 0.8, 0.85), SUIT, nu=32, nv=12)

    # Chest unit: a dark box with a screen, two knobs and a row of buttons.
    m.rbox("chest", (0, 0.142, -0.43), (0.105, 0.04, 0.08), 0.014, HOSES)
    m.rbox("chest.screen", (-0.04, 0.182, -0.41), (0.045, 0.004, 0.034), 0.004, VISOR)
    m.lathe("chest.knob", (0.052, 0.18, -0.4), Y, ((0, 0.017), (0.014, 0.017), (0.019, 0.012)), RING, n=16)
    m.lathe("chest.dial", (0.052, 0.18, -0.458), Y, ((0, 0.012), (0.01, 0.012), (0.013, 0.008)), ACCENT, n=14)
    for i in range(3):
        m.rbox("chest.button%d" % i, (-0.07 + 0.03 * i, 0.182, -0.472), (0.009, 0.004, 0.007), 0.003, ACCENT if i == 0 else RING, k=1)

    # Backpack: life support with a big panel in the player's colour, thruster pods at the corners, an antenna.
    m.rbox("pack", (0, -0.287, -0.435), (0.215, 0.105, 0.285), 0.045, SUIT, k=3)
    m.rbox("pack.panel", (0, -0.392, -0.4), (0.145, 0.012, 0.17), 0.011, ACCENT)
    m.rbox("pack.vent", (0, -0.392, -0.64), (0.12, 0.01, 0.034), 0.009, CUFFS)
    m.rbox("pack.stripe", (0.216, -0.287, -0.37), (0.01, 0.05, 0.15), 0.009, ACCENT, mirror=True)
    m.rbox("pack.top", (0, -0.287, -0.152), (0.15, 0.07, 0.012), 0.01, HOSES)
    nozzle = ((0, 0.011), (0.03, 0.025), (0.03, 0.02), (0.01, 0.007))
    for z, up in ((-0.2, 1.0), (-0.67, -1.0)):
        m.rbox("pack.pod%+.0f" % up, (0.2, -0.35, z), (0.038, 0.042, 0.046), 0.012, HOSES, mirror=True)
        m.lathe("pack.jet.side%+.0f" % up, (0.236, -0.35, z), X, nozzle, RING, n=12, mirror=True)
        m.lathe("pack.jet.back%+.0f" % up, (0.2, -0.39, z), -Y, nozzle, RING, n=12, mirror=True)
        m.lathe("pack.jet.end%+.0f" % up, (0.2, -0.35, z + up * 0.044), Z * up, nozzle, RING, n=12, mirror=True)
    m.tube("pack.antenna", Path(((0.15, -0.31, -0.15), (0.155, -0.318, 0.03), (0.16, -0.335, 0.17)), (0.006, 0.005, 0.004)), HOSES, n=8, seg=0.05)
    m.sell("pack.antenna.tip", SEll((0.16, -0.336, 0.178), (0.012, 0.012, 0.012)), ACCENT, nu=10, nv=6)

    # Hoses: one from each side of the chest unit over the shoulder to the pack, one from the pack to the helmet.
    hose = ribs(0.004, 0.024)
    over = [hut.onto((0.168, y, -0.2), 0.012) for y in (0.1, 0.0, -0.1)]
    m.tube("hose", Path([V((0.08, 0.15, -0.37)), hut.onto((0.13, 0.14, -0.29), 0.014)] + over + [V((0.14, -0.2, -0.26))], [0.015] * 6),
           HOSES, n=8, seg=0.006, ripple=hose, caps=("flat", "flat"), sharp=60, mirror=True)
    socket = helmet.c + V((0, -1, -0.16))
    m.tube("hose.helmet", Path(((0, -0.3, -0.16), (0, -0.306, -0.09), (0, -0.288, -0.035), helmet.onto(socket, -0.005)), [0.016] * 4),
           HOSES, n=8, seg=0.006, ripple=hose, caps=("flat", "flat"), sharp=60)
    m.torus("hose.helmet.ring", helmet.onto(socket, 0.004), socket - helmet.c, 0.021, 0.021, 0.007, RING, nu=16, nv=6)

    # Arms. The right one holds the tool out in front; the left one floats, relaxed.
    def arm(name, bones, shoulder, elbow, wrist, fwd, back, handed, curls):
        p = jointed((shoulder, elbow, wrist), (0.084, 0.071, 0.057), 0.1)
        limbs.append(Limb(name, bones, shoulder, elbow, wrist, 0.1))
        m.sell(name + ".shoulder", SEll(shoulder, (0.097, 0.097, 0.097)), ACCENT, nu=20, nv=10)
        m.tube(name, p, SUIT, n=16)
        c, t, u, v, ru, rv = p.at(0.62)
        m.torus(name + ".shoulder.ring", c, t, ru + 0.006, rv + 0.006, 0.012, RING)
        m.tube(name + ".elbow", p, CUFFS, x0=1.08, x1=1.92, grow=0.003, n=16, seg=0.0065, ripple=ribs(0.008, 0.026), caps=("flat", "flat"), sharp=60)
        m.tube(name + ".band", p, ACCENT, x0=2.3, x1=2.75, grow=0.005, n=16, caps=("flat", "flat"))
        fwd = V(fwd).normalized()
        m.lathe(name + ".wrist", wrist - fwd * 0.014, fwd, ((0, 0.058), (0.008, 0.064), (0.026, 0.064), (0.034, 0.056)), RING, n=20)
        m.hand(name + ".hand", wrist + fwd * 0.016, fwd, back, handed, curls)

    grip_curls = (rad(25), rad(95), rad(165))
    wrist_r = V((0.275, 0.25, -0.5))
    arm("arm.R", (UPPER_ARM_R, FOREARM_R), V((0.252, -0.035, -0.31)), V((0.328, 0.02, -0.555)), wrist_r, Y, X, 1.0, grip_curls)
    arm("arm.L", (UPPER_ARM_L, FOREARM_L), V((-0.252, -0.035, -0.31)), V((-0.335, 0.0, -0.56)), V((-0.285, 0.2, -0.665)), (0.16, 0.8, -0.56),
        (-0.75, 0.15, 0.6), -1.0, (rad(14), rad(40), rad(66)))

    # The tool: a pistol grip under a boxy body with a barrel. Beams start at the barrel's tip.
    grip = wrist_r + V((-0.03, 0.105, 0.0))
    body = grip + V((0, 0.045, 0.092))
    m.lathe("tool.grip", grip - Z * 0.07, Z, ((0, 0.019), (0.004, 0.021), (0.13, 0.021)), HOSES, n=14)
    m.rbox("tool.body", body, (0.032, 0.115, 0.036), 0.012, HOSES)
    m.rbox("tool.stripe", body + X * 0.031, (0.004, 0.075, 0.013), 0.003, ACCENT, k=2)
    m.rbox("tool.stripe.inner", body - X * 0.031, (0.004, 0.075, 0.013), 0.003, ACCENT, k=2)
    m.rbox("tool.sight", body + V((0, -0.02, 0.042)), (0.01, 0.06, 0.01), 0.005, CUFFS, k=2)
    barrel = ((0, 0.024), (0.03, 0.024), (0.036, 0.017), (0.1, 0.017), (0.106, 0.022), (0.135, 0.022), (0.135, 0.013), (0.105, 0.01))
    m.lathe("tool.barrel", body + Y * 0.11, Y, barrel, RING, n=18)
    m.lathe("tool.tank", body - Y * 0.11, -Y, ((0, 0.024), (0.045, 0.024), (0.06, 0.014)), RING, n=16)
    muzzle = body + Y * (0.11 + 0.135)

    # Legs: ribbed knees with a pad in the player's colour, dark boots. The left knee is bent a little more.
    def leg(name, bones, hip, knee, ankle, pitch):
        p = jointed((hip, knee, ankle), (0.11, 0.089, 0.071), 0.09)
        limbs.append(Limb(name, bones, hip, knee, ankle, 0.09))
        m.tube(name, p, SUIT, n=18)
        m.tube(name + ".knee", p, CUFFS, x0=1.0, x1=2.0, grow=0.003, n=18, seg=0.0065, ripple=ribs(0.008, 0.026), caps=("flat", "flat"), sharp=60)
        c, t, u, v, ru, rv = p.at(1.5)
        front = perp(t, Y)
        m.sell(name + ".kneepad", SEll(c + front * (ru + 0.004), (0.068, 0.034, 0.088), 0.6, 0.7, rot=columns(t.cross(front), front, t)), ACCENT, nu=20, nv=10)
        c, t, u, v, ru, rv = p.at(2.72)
        m.torus(name + ".ankle.ring", c, t, ru + 0.005, rv + 0.005, 0.012, RING)
        toe, top = V((0, math.cos(pitch), -math.sin(pitch))), V((0, math.sin(pitch), math.cos(pitch)))
        rot = columns(X, toe, top)
        foot = V(ankle) + toe * 0.066 - top * 0.04
        m.sell(name + ".boot", SEll(foot, (0.076, 0.152, 0.072), 0.65, 0.75, rot=rot), CUFFS, nu=20, nv=10)
        m.sell(name + ".sole", SEll(foot - top * 0.05, (0.08, 0.158, 0.03), 0.45, 0.75, rot=rot), HOSES, nu=20, nv=8)
        m.tube(name + ".band", p, ACCENT, x0=0.5, x1=0.72, grow=0.005, n=18, caps=("flat", "flat"))

    leg("leg.R", (THIGH_R, SHIN_R), V((0.107, -0.03, -0.845)), V((0.13, 0.16, -1.215)), V((0.14, 0.0, -1.535)), rad(18))
    leg("leg.L", (THIGH_L, SHIN_L), V((-0.107, -0.03, -0.845)), V((-0.128, 0.215, -1.19)), V((-0.142, 0.09, -1.52)), rad(26))
    return m, muzzle, limbs


# ------------------------------------------------------------------------------------------------ packing

def to_meshes(model, limbs):
    """One Blender mesh per part, smooth-shaded with creases where faces meet at more than the part's angle,
    each with its slot and the rule that says which bones its points follow."""
    meshes = []
    for name, pts, faces, slot, sharp in model.parts:
        me = bpy.data.meshes.new(name)
        me.from_pydata([tuple(p) for p in pts], [], faces)
        me.validate()
        me.update()
        me.polygons.foreach_set("use_smooth", [True] * len(me.polygons))
        me.set_sharp_from_angle(angle=rad(sharp))
        meshes.append((me, slot, skin_rule(limbs, name, pts)))
    return meshes


def pack(meshes, muzzle, limbs):
    index, positions, normals, skin = {}, [], [], []
    triangles = [[] for _ in SLOT_NAMES]
    dropped, inside_out, torn, volume = 0, {}, {}, 0.0
    for me, slot, rule in meshes:
        me.calc_loop_triangles()
        corner_normals = me.corner_normals
        for lt in me.loop_triangles:
            keys, follows = [], {}
            for loop in lt.loops:
                p, n = me.vertices[me.loops[loop].vertex_index].co, corner_normals[loop].vector
                pos = (round(p.x, 5), round(p.z, 5), round(p.y, 5))  # Unity: x right, y up, z forward
                keys.append((pos, tuple(max(-127, min(127, int(round(c * 127)))) for c in (n.x, n.z, n.y))))
                follows[keys[-1]] = rule(p)
            ka, kb, kc = keys[0], keys[2], keys[1]  # reversed: the axis swap mirrors the figure
            pa, pb, pc = V(ka[0]), V(kb[0]), V(kc[0])
            face = (pb - pa).cross(pc - pa)
            if face.length < 1e-10:
                dropped += 1
                continue
            if face.dot(V(ka[1]) + V(kb[1]) + V(kc[1])) <= 0:
                inside_out[me.name] = inside_out.get(me.name, 0) + 1
            volume += pa.dot(pb.cross(pc)) / 6
            for key in (ka, kb, kc):
                if key not in index:
                    index[key] = len(positions)
                    positions.append(key[0])
                    normals.append(key[1])
                    skin.append(follows[key])
                elif skin[index[key]] != follows[key]:
                    torn[me.name] = torn.get(me.name, 0) + 1
                triangles[slot].append(index[key])
    if inside_out:
        raise SystemExit("Triangles facing away from their normals (%s); nothing was written." % ", ".join("%s %d" % kv for kv in inside_out.items()))
    if torn:
        raise SystemExit("Points shared by parts that follow different bones (%s); nothing was written." % ", ".join("%s %d" % kv for kv in torn.items()))
    if volume <= 0:
        raise SystemExit("The figure is inside out (it encloses %.3f cubic metres); nothing was written." % volume)
    if len(positions) > MAX_VERTICES:
        raise SystemExit("%d vertices is more than the %d the mod can load; nothing was written." % (len(positions), MAX_VERTICES))
    for name, tris in zip(SLOT_NAMES, triangles):
        if not tris or len(tris) > 3 * 200000:
            raise SystemExit("The %s slot has %d triangles; the mod loads 1 to 200000. Nothing was written." % (name, len(tris) // 3))

    bones = [None] * len(BONE_NAMES)
    bones[BODY] = (-1, V((0, 0, 0)), V((0, 0, 0)))
    for limb in limbs:
        bones[limb.upper] = (BODY, limb.top, limb.joint)
        bones[limb.lower] = (limb.upper, limb.joint, limb.end)
    if None in bones:
        raise SystemExit("The %s bone belongs to no limb; nothing was written." % BONE_NAMES[bones.index(None)])

    raw = bytearray(struct.pack("<Iiii", 0x56414353, 2, len(positions), len(SLOT_NAMES)))
    for p in positions:
        raw += struct.pack("<3f", *p)
    for n in normals:
        raw += struct.pack("<3b", *n)
    for tris in triangles:
        raw += struct.pack("<i", len(tris)) + struct.pack("<%dH" % len(tris), *tris)
    raw += struct.pack("<3f", muzzle.x, muzzle.z, muzzle.y)
    raw += struct.pack("<i", len(bones))
    for parent, head, tail in bones:
        raw += struct.pack("<b6f", parent, head.x, head.z, head.y, tail.x, tail.z, tail.y)
    for points_bones in skin:
        raw += struct.pack("<3B", *points_bones)
    raw += struct.pack("<B", FOREARM_R)
    deflater = zlib.compressobj(9, zlib.DEFLATED, -15)
    packed = bytearray(deflater.compress(bytes(raw)) + deflater.flush())
    key = 0x5EED1E55
    for i in range(len(packed)):
        key = (key * 1664525 + 1013904223) & 0xFFFFFFFF
        packed[i] ^= key >> 24
    lo = [min(p[i] for p in positions) for i in range(3)]
    hi = [max(p[i] for p in positions) for i in range(3)]
    print("Astronaut: %d vertices, %d triangles (%s), %d zero-area triangles dropped" % (
        len(positions), sum(len(t) for t in triangles) // 3, ", ".join("%s %d" % (n, len(t) // 3) for n, t in zip(SLOT_NAMES, triangles)), dropped))
    print("  Unity bounds x %.3f..%.3f, y %.3f..%.3f, z %.3f..%.3f; muzzle %.3f, %.3f, %.3f" % (
        lo[0], hi[0], lo[1], hi[1], lo[2], hi[2], muzzle.x, muzzle.z, muzzle.y))
    print("  %d bones; points per bone: %s; %d points bend with a joint" % (
        len(bones), ", ".join("%s %d" % (name, sum(1 for s in skin if s[2] == 255 and s[0] == i)) for i, name in enumerate(BONE_NAMES)),
        sum(1 for s in skin if s[2] != 255)))
    return b"SCA1" + struct.pack("<i", len(raw)) + bytes(packed)


# ------------------------------------------------------------------------------------------------ preview

def render_preview(meshes, folder, accent):
    """A sheet of four views with flat colours like the game's, to judge the shape by. Not part of the build."""
    import numpy as np
    scene = bpy.context.scene
    for ob in list(scene.objects):
        bpy.data.objects.remove(ob)
    materials = []
    for name, (colour, metallic, smoothness) in zip(SLOT_NAMES, LOOKS):
        mat = bpy.data.materials.new(name)
        if mat.node_tree is None:
            mat.use_nodes = True
        bsdf = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
        bsdf.inputs["Base Color"].default_value = (*(accent if name == "accent" else colour), 1.0)
        bsdf.inputs["Metallic"].default_value = metallic
        bsdf.inputs["Roughness"].default_value = 1.0 - smoothness
        materials.append(mat)
    for me, slot, rule in meshes:
        me.materials.append(materials[slot])
        scene.collection.objects.link(bpy.data.objects.new(me.name, me))

    world = scene.world or bpy.data.worlds.new("world")
    scene.world = world
    if world.node_tree is None:
        world.use_nodes = True
    background = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
    background.inputs[0].default_value = (0.16, 0.17, 0.2, 1.0)
    background.inputs[1].default_value = 1.0
    for name, energy, direction in (("key", 4.0, V((-0.5, -0.75, -0.6))), ("fill", 1.2, V((0.8, 0.3, -0.2))), ("rim", 2.0, V((0.3, 0.9, 0.1)))):
        light = bpy.data.lights.new(name, "SUN")
        light.energy = energy
        light.angle = rad(12)
        ob = bpy.data.objects.new(name, light)
        ob.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
        scene.collection.objects.link(ob)
    camera = bpy.data.objects.new("camera", bpy.data.cameras.new("camera"))
    camera.data.lens = 60
    scene.collection.objects.link(camera)
    scene.camera = camera

    scene.render.engine = "CYCLES"
    scene.cycles.samples = 64
    scene.cycles.use_denoising = True
    scene.render.resolution_x, scene.render.resolution_y, scene.render.resolution_percentage = 620, 860, 100
    scene.render.image_settings.file_format = "PNG"
    try:
        scene.view_settings.view_transform = "Standard"
    except TypeError:
        pass
    folder = os.path.abspath(folder)  # Blender resolves a relative render path against the drive, not this folder
    os.makedirs(folder, exist_ok=True)
    views = (("front", 28, 8, 3.9, (0, 0, -0.72)), ("back", 205, 12, 3.9, (0, 0, -0.72)),
             ("side", 92, 4, 3.9, (0, 0, -0.72)), ("close", -22, 2, 1.75, (0.05, 0.05, -0.2)))
    tiles = []
    for name, azimuth, elevation, distance, target in views:
        a, e = rad(azimuth), rad(elevation)
        camera.location = V(target) + V((math.sin(a) * math.cos(e), math.cos(a) * math.cos(e), math.sin(e))) * distance
        camera.rotation_euler = (V(target) - camera.location).to_track_quat("-Z", "Y").to_euler()
        scene.render.filepath = os.path.join(folder, "view_" + name + ".png")
        bpy.ops.render.render(write_still=True)
        image = bpy.data.images.load(scene.render.filepath)
        pixels = np.empty(image.size[0] * image.size[1] * 4, dtype=np.float32)
        image.pixels.foreach_get(pixels)
        tiles.append(pixels.reshape(image.size[1], image.size[0], 4))
    sheet = np.concatenate(tiles, axis=1)
    out = bpy.data.images.new("sheet", sheet.shape[1], sheet.shape[0], alpha=True)
    out.pixels.foreach_set(sheet.ravel())
    out.filepath_raw = os.path.join(folder, "avatar.png")
    out.file_format = "PNG"
    out.save()
    print("Preview: " + out.filepath_raw)


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    options = dict(zip(args[::2], args[1::2]))
    if "--out" not in options or len(args) % 2 or set(options) - {"--out", "--preview", "--accent"}:
        raise SystemExit("Usage: blender -b --factory-startup --python make_avatar.py -- --out Avatar.bin [--preview folder] [--accent r,g,b]")
    accent = tuple(float(c) for c in options.get("--accent", "1,0.55,0.1").split(","))
    if len(accent) != 3:
        raise SystemExit("--accent takes three numbers, for example 1,0.55,0.1")
    model, muzzle, limbs = build()
    meshes = to_meshes(model, limbs)
    blob = pack(meshes, muzzle, limbs)
    try:
        with open(options["--out"] + ".tmp", "wb") as f:
            f.write(blob)
        os.replace(options["--out"] + ".tmp", options["--out"])
    finally:
        if os.path.exists(options["--out"] + ".tmp"):
            os.remove(options["--out"] + ".tmp")
    print("Wrote %s (%d bytes)" % (options["--out"], len(blob)))
    if "--preview" in options:
        render_preview(meshes, options["--preview"], accent)


main()
