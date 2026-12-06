using System;
using System.IO;
using System.IO.Compression;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The astronaut mesh, embedded in the mod's DLL in the mod's own packed format (a small header, then
    /// deflate-compressed vertex and triangle arrays scrambled with a fixed keystream). This fork's model is
    /// its own: tools/avatar/make_avatar.py generates and packs assets/Avatar.bin. The scrambling is kept from
    /// the original mod, whose licensed model could not ship as a plain model file; it lets one decoder read
    /// both. Decoding only produces arrays for a Unity mesh: vertices, normals, indices, and from format version 2
    /// the bones and which of them each vertex follows. A version 1 model has no joints: it decodes as one bone
    /// at the origin that every vertex follows.
    /// Pure C# (no Unity calls) so it can run on a worker thread and be tested outside the game.
    ///
    /// Rail contract: this is the door for packed data. Anything that does not add up (sizes, indices, a bone that
    /// hangs on a later bone, a vertex on a bone that is not there, a joint that is not a number) is refused with
    /// an exception, and the caller draws the simple figure. Nothing is repaired: a model is whole or not used.
    /// </summary>
    internal sealed class AvatarData
    {
        public const string ResourceName = "ShipbreakerCoop.Avatar.bin";

        // Material slots, in the order they are stored.
        public const int SlotVisor = 0;
        public const int SlotVisorRing = 1;
        public const int SlotSuit = 2;
        public const int SlotAccent = 3;
        public const int SlotCuffs = 4;
        public const int SlotHoses = 5;

        public int VertexCount;
        public float[] Positions; // xyz, avatar space (origin = the player's eyes, +Z = where they look)
        public float[] Normals;   // xyz
        public int[][] Triangles; // per material slot
        public float[] Muzzle;    // where tool beams start (the right hand)
        public int BoneCount;     // at least 1
        public sbyte[] BoneParent; // the bone each bone hangs on, always an earlier one; -1 for the first, the root
        public float[] BoneHead;  // xyz per bone, avatar space: the joint the bone turns about
        public float[] BoneTail;  // xyz per bone: where the bone ends
        public byte[] Bone0;      // per vertex: the two bones it follows (the same one twice for a stiff vertex)
        public byte[] Bone1;
        public byte[] Share0;     // per vertex: how much of it follows Bone0, out of 255; the rest follows Bone1
        public int MuzzleBone;    // the bone the muzzle follows

        private const int kMaxBones = 16;

        public static AvatarData Decode(byte[] blob)
        {
            if (blob == null || blob.Length < 8 || blob[0] != 'S' || blob[1] != 'C' || blob[2] != 'A' || blob[3] != '1')
            {
                throw new InvalidDataException("bad avatar data");
            }
            int rawLength = BitConverter.ToInt32(blob, 4);
            if (rawLength <= 0 || rawLength > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("bad avatar data length");
            }
            var packed = new byte[blob.Length - 8];
            uint key = 0x5EED1E55;
            for (int i = 0; i < packed.Length; i++)
            {
                key = unchecked(key * 1664525u + 1013904223u);
                packed[i] = (byte)(blob[8 + i] ^ (byte)(key >> 24));
            }
            var raw = new byte[rawLength];
            using (var ms = new MemoryStream(packed))
            using (var z = new DeflateStream(ms, CompressionMode.Decompress))
            {
                int read = 0;
                while (read < rawLength)
                {
                    int n = z.Read(raw, read, rawLength - read);
                    if (n <= 0)
                    {
                        break;
                    }
                    read += n;
                }
                if (read != rawLength)
                {
                    throw new InvalidDataException("truncated avatar data");
                }
            }

            using (var r = new BinaryReader(new MemoryStream(raw)))
            {
                if (r.ReadUInt32() != 0x56414353u) // "SCAV"
                {
                    throw new InvalidDataException("bad avatar mesh header");
                }
                int version = r.ReadInt32();
                if (version != 1 && version != 2)
                {
                    throw new InvalidDataException("unsupported avatar mesh version");
                }
                var d = new AvatarData();
                int nv = r.ReadInt32();
                int slots = r.ReadInt32();
                if (nv <= 0 || nv > 65535 || slots <= 0 || slots > 16)
                {
                    throw new InvalidDataException("bad avatar mesh sizes");
                }
                d.VertexCount = nv;
                d.Positions = new float[nv * 3];
                for (int i = 0; i < nv * 3; i++)
                {
                    d.Positions[i] = r.ReadSingle();
                }
                d.Normals = new float[nv * 3];
                for (int i = 0; i < nv; i++)
                {
                    float x = r.ReadSByte() / 127f;
                    float y = r.ReadSByte() / 127f;
                    float zc = r.ReadSByte() / 127f;
                    float l = (float)Math.Sqrt(x * x + y * y + zc * zc);
                    if (l < 1e-6f)
                    {
                        l = 1f;
                    }
                    d.Normals[i * 3] = x / l;
                    d.Normals[i * 3 + 1] = y / l;
                    d.Normals[i * 3 + 2] = zc / l;
                }
                d.Triangles = new int[slots][];
                for (int s = 0; s < slots; s++)
                {
                    int count = r.ReadInt32();
                    if (count < 0 || count % 3 != 0 || count > 3 * 200000)
                    {
                        throw new InvalidDataException("bad avatar index count");
                    }
                    var tris = new int[count];
                    for (int i = 0; i < count; i++)
                    {
                        int v = r.ReadUInt16();
                        if (v >= nv)
                        {
                            throw new InvalidDataException("bad avatar index");
                        }
                        tris[i] = v;
                    }
                    d.Triangles[s] = tris;
                }
                d.Muzzle = new[] { r.ReadSingle(), r.ReadSingle(), r.ReadSingle() };
                ReadJoints(r, d, version);
                return d;
            }
        }

        private static void ReadJoints(BinaryReader r, AvatarData d, int version)
        {
            int nv = d.VertexCount;
            int bones = version == 1 ? 1 : r.ReadInt32();
            if (bones <= 0 || bones > kMaxBones)
            {
                throw new InvalidDataException("bad avatar bone count");
            }
            d.BoneCount = bones;
            d.BoneParent = new sbyte[bones];
            d.BoneHead = new float[bones * 3];
            d.BoneTail = new float[bones * 3];
            d.Bone0 = new byte[nv];
            d.Bone1 = new byte[nv];
            d.Share0 = new byte[nv];
            if (version == 1)
            {
                d.BoneParent[0] = -1;
                for (int i = 0; i < nv; i++)
                {
                    d.Share0[i] = 255;
                }
                return;
            }
            for (int b = 0; b < bones; b++)
            {
                int parent = r.ReadSByte();
                if (b == 0 ? parent != -1 : (parent < 0 || parent >= b))
                {
                    throw new InvalidDataException("bad avatar bone parent");
                }
                d.BoneParent[b] = (sbyte)parent;
                for (int k = 0; k < 6; k++)
                {
                    float f = r.ReadSingle();
                    if (float.IsNaN(f) || float.IsInfinity(f))
                    {
                        throw new InvalidDataException("bad avatar joint");
                    }
                    (k < 3 ? d.BoneHead : d.BoneTail)[b * 3 + k % 3] = f;
                }
            }
            for (int i = 0; i < nv; i++)
            {
                d.Bone0[i] = r.ReadByte();
                d.Bone1[i] = r.ReadByte();
                d.Share0[i] = r.ReadByte();
                if (d.Bone0[i] >= bones || d.Bone1[i] >= bones)
                {
                    throw new InvalidDataException("bad avatar vertex bone");
                }
            }
            d.MuzzleBone = r.ReadByte();
            if (d.MuzzleBone >= bones)
            {
                throw new InvalidDataException("bad avatar muzzle bone");
            }
        }
    }
}
