using UnityEngine;

namespace ShipbreakerCoop
{
    // Measures the free room above and below a player, for FigureFit. The one place the figure asks the physics engine.
    //
    // The decision this owns: what is in a figure's way. That is whatever the local player's own body is stopped by
    // (walls, ship parts, loose objects), read from the game's own collision settings for the layer the player's
    // body is on, without that layer itself (other players' bodies) and without trigger volumes.
    //
    // Rail contract:
    //   Place   A place that is not a number, or an up direction without length, reads as open room both ways.
    //   Room    Metres from the player's point to the nearest surface along up and along down, at most
    //           FigureFit.OpenRoom. Something already at the player's point (our copy of the ship differs from
    //           theirs) reads as no room either way, so the figure is held small and centred.
    //   Layers  Looked up again every few seconds. Until a local player with a solid body is found (the menus), and
    //           whenever one cannot be found, the last answer stands; the first is the engine's default for rays.
    //           Each change is logged once.
    internal sealed class FigureProbe
    {
        // Thinner than the player's ball (0.32 m): a cast does not report what it starts inside, and a ball resting
        // on a floor has that floor 0.32 m from its middle.
        private const float kThin = 0.12f;
        private const float kLayersEvery = 3f; // seconds

        private int mLayers = Physics.DefaultRaycastLayers;
        private float mNextLook;

        public void Measure(Vector3 point, Vector3 up, out float roomUp, out float roomDown)
        {
            float length = up.magnitude;
            if (!(length > 1e-3f) || float.IsInfinity(length) || float.IsNaN(point.x + point.y + point.z) || float.IsInfinity(point.x + point.y + point.z))
            {
                roomUp = roomDown = FigureFit.OpenRoom;
                return;
            }
            if (Time.unscaledTime >= mNextLook)
            {
                mNextLook = Time.unscaledTime + kLayersEvery;
                LookUpLayers();
            }
            if (Physics.CheckSphere(point, kThin, mLayers, QueryTriggerInteraction.Ignore))
            {
                roomUp = roomDown = 0f;
                return;
            }
            up /= length;
            roomUp = Room(point, up);
            roomDown = Room(point, -up);
        }

        private float Room(Vector3 point, Vector3 direction)
        {
            return Physics.SphereCast(point, kThin, direction, out RaycastHit hit, FigureFit.OpenRoom - kThin, mLayers, QueryTriggerInteraction.Ignore)
                ? hit.distance + kThin
                : FigureFit.OpenRoom;
        }

        private void LookUpLayers()
        {
            Transform player = GameInfo.LocalPlayer;
            if (player == null)
            {
                return;
            }
            foreach (Collider body in player.GetComponentsInChildren<Collider>())
            {
                if (body.isTrigger || !body.enabled)
                {
                    continue;
                }
                int own = body.gameObject.layer, layers = 0;
                for (int i = 0; i < 32; i++)
                {
                    if (i != own && !Physics.GetIgnoreLayerCollision(own, i))
                    {
                        layers |= 1 << i;
                    }
                }
                if (layers != mLayers)
                {
                    mLayers = layers;
                    CoopPlugin.Log.LogInfo($"Player figures: fitted around layers 0x{layers:X8} (a player's body is on layer {own}, {LayerMask.LayerToName(own)}).");
                }
                return;
            }
        }
    }
}
