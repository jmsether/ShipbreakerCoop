using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The astronaut that represents other players. The mesh and its joints are embedded in the mod
    /// (see AvatarData); the mesh is skinned to the bones of an AvatarBody and coloured with plain
    /// materials: white suit, dark visor, and accents in each player's colour. Falls back to the
    /// simple figure if anything goes wrong.
    /// </summary>
    internal static class AvatarModel
    {
        private enum LoadState
        {
            NotLoaded,
            Ready,
            Failed
        }

        private struct SlotLook
        {
            public Color Color;
            public float Metallic;
            public float Smoothness;

            public SlotLook(float r, float g, float b, float metallic, float smoothness)
            {
                Color = new Color(r, g, b, 1f);
                Metallic = metallic;
                Smoothness = smoothness;
            }
        }

        private static readonly SlotLook[] kLooks =
        {
            new SlotLook(0.05f, 0.07f, 0.11f, 0.5f, 0.92f),  // visor
            new SlotLook(0.60f, 0.62f, 0.66f, 0.85f, 0.65f), // visor ring
            new SlotLook(0.86f, 0.86f, 0.84f, 0.0f, 0.35f),  // suit
            new SlotLook(1f, 1f, 1f, 0.1f, 0.45f),           // accents (player colour)
            new SlotLook(0.18f, 0.18f, 0.20f, 0.3f, 0.40f),  // cuffs
            new SlotLook(0.30f, 0.30f, 0.32f, 0.1f, 0.30f),  // hoses
        };

        // Around the body bone, wide enough for any pose: the renderer is not asked to work this out each frame.
        private static readonly Bounds kBounds = new Bounds(new Vector3(0f, -0.75f, 0.1f), new Vector3(2.6f, 2.8f, 2.8f));

        private static LoadState sState;
        private static Mesh sMesh;
        private static AvatarData sData;
        private static Material[] sShared;
        private static Vector3 sMuzzle;
        private static string sStatus = "not loaded yet";
        private static readonly Dictionary<int, Material> sAccents = new Dictionary<int, Material>();

        public static bool Wanted => CoopPlugin.UseAstronautModel == null || CoopPlugin.UseAstronautModel.Value;

        /// <summary>Wanted and not known to be broken.</summary>
        public static bool Usable => Wanted && sState != LoadState.Failed;

        public static string Status => Wanted ? sStatus : "off";

        /// <summary>Creates an astronaut under parent in the given colour, or returns null (use the simple figure).</summary>
        public static AvatarBody TryBuild(Color color, Transform parent)
        {
            if (!Usable)
            {
                return null;
            }
            AvatarBody body = null;
            try
            {
                if (!AvatarMaterials.HasTemplate)
                {
                    return null; // no game material to copy yet; try again shortly
                }
                if (sState == LoadState.NotLoaded)
                {
                    Load();
                }
                if (sState != LoadState.Ready)
                {
                    return null;
                }
                if (sMesh == null)
                {
                    Fail("the model was unloaded");
                    return null;
                }
                int key = (Mathf.RoundToInt(color.r * 255f) << 16) | (Mathf.RoundToInt(color.g * 255f) << 8) | Mathf.RoundToInt(color.b * 255f);
                if (!sAccents.TryGetValue(key, out Material accent) || accent == null)
                {
                    accent = MakeMaterial("CoopAstronaut_Accent_" + key.ToString("X6"), new SlotLook(color.r, color.g, color.b, kLooks[AvatarData.SlotAccent].Metallic, kLooks[AvatarData.SlotAccent].Smoothness));
                    sAccents[key] = accent;
                }
                var mats = new Material[sShared.Length];
                for (int i = 0; i < mats.Length; i++)
                {
                    mats[i] = i == AvatarData.SlotAccent ? accent : sShared[i];
                }
                body = new AvatarBody("CoopAstronaut", parent, sMuzzle, sData);
                var skin = new GameObject("Skin");
                skin.transform.SetParent(body.Slide, false);
                SkinnedMeshRenderer mr = skin.AddComponent<SkinnedMeshRenderer>();
                mr.sharedMesh = sMesh;
                mr.bones = body.Bones;
                mr.rootBone = body.Bones[0];
                mr.localBounds = kBounds;
                mr.updateWhenOffscreen = false;
                mr.quality = SkinQuality.Bone2;
                mr.sharedMaterials = mats;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;
                return body;
            }
            catch (Exception ex)
            {
                if (body != null)
                {
                    UnityEngine.Object.Destroy(body.Root);
                }
                Fail("couldn't create the astronaut: " + ex.Message);
                return null;
            }
        }

        /// <summary>The packed model is embedded in the DLL. A build made without it draws players as simple figures.</summary>
        private static byte[] ReadEmbeddedModel()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(AvatarData.ResourceName))
            {
                if (s == null)
                {
                    Fail("the astronaut model isn't included in this build");
                    return null;
                }
                var blob = new byte[s.Length];
                int got = 0;
                while (got < blob.Length)
                {
                    int n = s.Read(blob, got, blob.Length - got);
                    if (n <= 0)
                    {
                        break;
                    }
                    got += n;
                }
                return blob;
            }
        }

        private static void Load()
        {
            byte[] blob = ReadEmbeddedModel();
            if (blob == null)
            {
                return;
            }
            AvatarData d = AvatarData.Decode(blob);

            int nv = d.VertexCount;
            var verts = new Vector3[nv];
            var normals = new Vector3[nv];
            for (int i = 0; i < nv; i++)
            {
                verts[i] = new Vector3(d.Positions[i * 3], d.Positions[i * 3 + 1], d.Positions[i * 3 + 2]);
                normals[i] = new Vector3(d.Normals[i * 3], d.Normals[i * 3 + 1], d.Normals[i * 3 + 2]);
            }
            var mesh = new Mesh
            {
                name = "CoopAstronaut",
                hideFlags = HideFlags.DontUnloadUnusedAsset,
                indexFormat = nv > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.subMeshCount = d.Triangles.Length;
            for (int s = 0; s < d.Triangles.Length; s++)
            {
                mesh.SetTriangles(d.Triangles[s], s, false);
            }
            // Each point follows one or two bones; the engine wants the heavier one first. A bone's rest place is its
            // joint, unturned, so the mesh is taken into a bone's own space by moving the joint to the origin.
            var weights = new BoneWeight[nv];
            for (int i = 0; i < nv; i++)
            {
                float share = d.Share0[i] / 255f;
                bool first = share >= 0.5f;
                weights[i] = new BoneWeight
                {
                    boneIndex0 = first ? d.Bone0[i] : d.Bone1[i],
                    weight0 = first ? share : 1f - share,
                    boneIndex1 = first ? d.Bone1[i] : d.Bone0[i],
                    weight1 = first ? 1f - share : share
                };
            }
            var rest = new Matrix4x4[d.BoneCount];
            for (int b = 0; b < rest.Length; b++)
            {
                rest[b] = Matrix4x4.Translate(-new Vector3(d.BoneHead[b * 3], d.BoneHead[b * 3 + 1], d.BoneHead[b * 3 + 2]));
            }
            mesh.boneWeights = weights;
            mesh.bindposes = rest;
            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);

            var shared = new Material[d.Triangles.Length];
            for (int i = 0; i < shared.Length; i++)
            {
                if (i != AvatarData.SlotAccent)
                {
                    SlotLook look = i < kLooks.Length ? kLooks[i] : kLooks[AvatarData.SlotSuit];
                    shared[i] = MakeMaterial("CoopAstronaut_" + i, look);
                }
            }
            sMesh = mesh;
            sData = d;
            sShared = shared;
            sMuzzle = new Vector3(d.Muzzle[0], d.Muzzle[1], d.Muzzle[2]);
            sState = LoadState.Ready;
            sStatus = "ready";
            CoopPlugin.Log.LogInfo($"Astronaut model ready ({nv} vertices, {d.BoneCount} bones).");
        }

        private static Material MakeMaterial(string name, SlotLook look)
        {
            Material m = AvatarMaterials.Make(look.Color, look.Metallic, look.Smoothness);
            if (m == null)
            {
                throw new InvalidOperationException("no material to copy");
            }
            m.name = name;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return m;
        }

        private static void Fail(string why)
        {
            sState = LoadState.Failed;
            sStatus = why + "; simple figures are used";
            CoopPlugin.Log.LogWarning("Astronaut model: " + why + ". Using simple player figures.");
        }
    }
}
